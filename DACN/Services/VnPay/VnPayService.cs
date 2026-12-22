using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DACN.Services.VnPay
{
    public enum VnPayCallbackStatus
    {
        /// <summary>Thanh toán thành công, vừa cộng tiền vào ví.</summary>
        Succeeded,
        /// <summary>Lần nạp này đã được xử lý trước đó (VNPay gọi lại / tải lại trang): không cộng thêm.</summary>
        AlreadyProcessed,
        /// <summary>VNPay báo thất bại hoặc khách hủy: đã ghi nhận, không cộng tiền.</summary>
        PaymentFailed,
        /// <summary>Đã hỏi VNPay: khách chưa thanh toán, link còn hạn.</summary>
        StillPending,
        /// <summary>Khách bỏ dở quá thời hạn thanh toán: không cộng tiền.</summary>
        Expired,
        /// <summary>Chưa hỏi được VNPay (mất mạng, VNPay báo lỗi): giữ nguyên trạng thái, hỏi lại sau.</summary>
        Unverified,
        InvalidSignature,
        NotFound,
        InvalidAmount,
        NotConfigured,
        Error
    }

    public sealed record VnPayCallbackResult(VnPayCallbackStatus Status, string Message, VnPayTopUp? TopUp = null, long? NewBalance = null)
    {
        /// <summary>Mã trả lời IPN theo tài liệu VNPay.</summary>
        public string IpnCode => Status switch
        {
            VnPayCallbackStatus.Succeeded or VnPayCallbackStatus.PaymentFailed => "00",
            VnPayCallbackStatus.AlreadyProcessed => "02",
            VnPayCallbackStatus.NotFound => "01",
            VnPayCallbackStatus.InvalidAmount => "04",
            VnPayCallbackStatus.InvalidSignature => "97",
            _ => "99"
        };

        public string IpnMessage => IpnCode switch
        {
            "00" => "Confirm Success",
            "02" => "Order already confirmed",
            "01" => "Order not found",
            "04" => "Invalid amount",
            "97" => "Invalid signature",
            _ => "Unknown error"
        };

        /// <summary>Tiền đã vào ví (vừa cộng hoặc đã cộng từ lần gọi trước).</summary>
        public bool IsCredited => Status == VnPayCallbackStatus.Succeeded
            || (Status == VnPayCallbackStatus.AlreadyProcessed && TopUp?.Status == VnPayTopUpStatus.Succeeded);
    }

    public interface IVnPayService
    {
        /// <summary>Đã có TmnCode + HashSecret chưa.</summary>
        bool IsConfigured { get; }

        /// <summary>Đang dùng môi trường thử nghiệm của VNPay (thẻ test, không mất tiền thật).</summary>
        bool IsSandbox { get; }

        /// <summary>Thời gian khách được phép hoàn tất thanh toán trên trang VNPay.</summary>
        int ExpireMinutes { get; }

        /// <summary>
        /// Ghi nhận một lần nạp (Pending) và trả về URL trang thanh toán VNPay.
        /// <paramref name="payBeforeUtc"/>: nạp để trả một đơn đang giữ chỗ thì hạn thanh toán không được muộn hơn mốc này;
        /// còn dưới <see cref="VnPayService.MinPayMinutes"/> phút thì từ chối, vì khách trả xong đơn cũng đã bị hủy.
        /// <paramref name="callbackUrl"/>: URL tuyệt đối VNPay chuyển khách về; <paramref name="appReturnUrl"/>: trang nội bộ quay lại sau khi nạp.
        /// </summary>
        Task<string> CreateTopUpUrlAsync(string userId, long amount, string clientIp, string callbackUrl, string? appReturnUrl, DateTime? payBeforeUtc = null);

        /// <summary>
        /// Xử lý dữ liệu VNPay gửi về (trang trả về hoặc IPN): kiểm tra chữ ký, số tiền, rồi cộng tiền vào ví đúng 1 lần.
        /// </summary>
        Task<VnPayCallbackResult> ProcessCallbackAsync(IEnumerable<KeyValuePair<string, string?>> query);

        /// <summary>
        /// Hỏi lại VNPay (API querydr) kết quả của một lần nạp chưa có kết quả rồi cập nhật: đã trả tiền thì cộng vào ví (đúng 1 lần),
        /// quá hạn mà chưa có kết quả thì chuyển Hết hạn. <paramref name="userId"/> khác null thì chỉ xử lý lần nạp của người đó.
        /// </summary>
        Task<VnPayCallbackResult> ReconcileAsync(long topUpId, string? userId = null, CancellationToken cancellationToken = default);

        /// <summary>Link để khách thanh toán tiếp một lần nạp đang chờ (cùng mã tham chiếu). null: đã có kết quả hoặc đã hết hạn.</summary>
        Task<string?> GetResumeUrlAsync(string userId, long topUpId, string clientIp, string callbackUrl);

        /// <summary>Các lần nạp còn phải hỏi lại VNPay (<see cref="VnPayTopUp.NeedsCheck"/>) của mọi tài khoản, cũ nhất trước.</summary>
        Task<List<long>> GetIdsToCheckAsync(CancellationToken cancellationToken = default);

        /// <summary>Các lần nạp đang chờ thanh toán của một người.</summary>
        Task<List<long>> GetPendingIdsAsync(string userId, CancellationToken cancellationToken = default);

        Task<List<VnPayTopUp>> GetRecentTopUpsAsync(string userId, int take);
    }

    /// <summary>
    /// Nạp tiền vào ví ảo qua cổng thanh toán VNPay (mặc định môi trường sandbox: thẻ test, tiền giả).
    /// Luồng: tạo VnPayTopUp Pending → chuyển khách sang VNPay → VNPay chuyển khách về /Wallet/VnPayReturn
    /// và gọi IPN /api/vnpay/ipn → kiểm tra chữ ký → cộng tiền bằng <see cref="IBankService"/> (giao dịch Deposit).
    /// Khách đóng tab trước khi quay về thì <see cref="VnPayReconcileWorker"/> hỏi lại VNPay để giao dịch không bị treo.
    /// </summary>
    public class VnPayService : IVnPayService
    {
        public const string HttpClientName = "vnpay";

        /// <summary>Thời gian tối thiểu để khách kịp nhập thẻ và OTP trên trang VNPay.</summary>
        public const int MinPayMinutes = 3;

        /// <summary>Chờ thêm sau hạn thanh toán: khách có thể đang nhập OTP ở phút cuối.</summary>
        public const int ExpireGraceMinutes = 5;

        /// <summary>Hết hạn mà VNPay chưa xác nhận được thì hỏi lại thêm bấy nhiêu ngày.</summary>
        private const int RecheckDays = 7;

        /// <summary>vnp_TransactionStatus: giao dịch chưa hoàn tất.</summary>
        private const string NotCompleted = "01";

        private readonly ApplicationDbContext _db;
        private readonly IBankService _bank;
        private readonly IHttpClientFactory _http;
        private readonly VnPayOptions _options;
        private readonly TimeProvider _time;
        private readonly ILogger<VnPayService> _logger;

        public VnPayService(ApplicationDbContext db, IBankService bank, IHttpClientFactory http, IOptions<VnPayOptions> options, TimeProvider time, ILogger<VnPayService> logger)
        {
            _db = db;
            _bank = bank;
            _http = http;
            _options = options.Value;
            _time = time;
            _logger = logger;
        }

        public bool IsConfigured => _options.IsConfigured;

        // Môi trường test của VNPay: sandbox.vnpayment.vn (cũ) hoặc *.vnpaytest.vn (mới)
        public bool IsSandbox => _options.PaymentUrl.Contains("sandbox", StringComparison.OrdinalIgnoreCase)
                                 || _options.PaymentUrl.Contains("vnpaytest", StringComparison.OrdinalIgnoreCase);

        public int ExpireMinutes => _options.ExpireMinutes;

        private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

        /// <summary>Ngày giờ gửi cho VNPay: GMT+7, dạng yyyyMMddHHmmss.</summary>
        private static string VnpDate(DateTime utc) => VnTime.FromUtc(utc).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);


        /// <summary>vnp_CreateDate đã gửi khi tạo link: chính là 12 số đầu của mã tham chiếu (yyMMddHHmmss).</summary>
        public static string CreateDateOf(string txnRef) => "20" + txnRef[..12];

        public async Task<string> CreateTopUpUrlAsync(string userId, long amount, string clientIp, string callbackUrl, string? appReturnUrl, DateTime? payBeforeUtc = null)
        {
            if (!IsConfigured) throw new BankException("Chưa cấu hình cổng VNPay.");
            if (amount < PaymentPolicy.MinDeposit || amount > PaymentPolicy.MaxDeposit)
                throw new BankException($"Số tiền nạp phải từ {PaymentPolicy.MinDeposit:N0} ₫ đến {PaymentPolicy.MaxDeposit:N0} ₫.");

            var now = UtcNow;
            var expiresAt = now.AddMinutes(_options.ExpireMinutes);
            if (payBeforeUtc < expiresAt) expiresAt = payBeforeUtc.Value;
            if (expiresAt < now.AddMinutes(Math.Min(MinPayMinutes, _options.ExpireMinutes)))
                throw new BankException($"Đơn sắp hết thời gian giữ chỗ, không đủ {MinPayMinutes} phút để thanh toán qua VNPay. Hãy nạp ví trước rồi đặt lại khung giờ này.");

            VnPayTopUp topUp = null!;
            for (int attempt = 0; ; attempt++)
            {
                topUp = new VnPayTopUp
                {
                    // 12 số ngày giờ + 6 số ngẫu nhiên: không trùng trong ngày như VNPay yêu cầu
                    TxnRef = VnpDate(now)[2..] + RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6"),
                    UserId = userId,
                    Amount = amount,
                    Status = VnPayTopUpStatus.Pending,
                    ReturnUrl = appReturnUrl?.Length > 500 ? null : appReturnUrl,
                    CreatedAt = now,
                    ExpiresAt = expiresAt
                };
                _db.VnPayTopUps.Add(topUp);
                try
                {
                    await _db.SaveChangesAsync();
                    break;
                }
                catch (DbUpdateException) when (attempt < 3)
                {
                    _db.Entry(topUp).State = EntityState.Detached; // trùng TxnRef (rất hiếm): sinh mã khác
                }
            }

            _logger.LogInformation("VNPay: tạo yêu cầu nạp {Amount} ₫, mã tham chiếu {TxnRef}", amount, topUp.TxnRef);
            return await BuildPaymentUrlAsync(topUp, clientIp, callbackUrl);
        }

        public async Task<string?> GetResumeUrlAsync(string userId, long topUpId, string clientIp, string callbackUrl)
        {
            if (!IsConfigured) return null;
            var topUp = await _db.VnPayTopUps.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == topUpId && t.UserId == userId && t.Status == VnPayTopUpStatus.Pending);
            if (topUp == null || UtcNow >= topUp.ExpiresAt) return null;
            return await BuildPaymentUrlAsync(topUp, clientIp, callbackUrl);
        }

        private async Task<string> BuildPaymentUrlAsync(VnPayTopUp topUp, string clientIp, string callbackUrl)
        {
            var account = await _bank.EnsureAccountAsync(topUp.UserId);
            var parameters = new Dictionary<string, string?>
            {
                ["vnp_Version"] = "2.1.0",
                ["vnp_Command"] = "pay",
                ["vnp_TmnCode"] = _options.TmnCode,
                ["vnp_Amount"] = (topUp.Amount * 100).ToString(CultureInfo.InvariantCulture), // VNPay tính theo đơn vị 1/100 đồng
                ["vnp_CurrCode"] = "VND",
                ["vnp_TxnRef"] = topUp.TxnRef,
                // Tiếng Việt không dấu, không ký tự đặc biệt (theo tài liệu VNPay)
                ["vnp_OrderInfo"] = $"Nap tien vao vi DatSan247 tai khoan {account.AccountNo} so tien {topUp.Amount}",
                ["vnp_OrderType"] = "other",
                ["vnp_Locale"] = "vn",
                ["vnp_ReturnUrl"] = callbackUrl,
                ["vnp_IpAddr"] = clientIp,
                ["vnp_CreateDate"] = CreateDateOf(topUp.TxnRef),
                ["vnp_ExpireDate"] = VnpDate(topUp.ExpiresAt)
            };
            return VnPaySigner.CreatePaymentUrl(_options.PaymentUrl, parameters, _options.HashSecret);
        }

        public async Task<VnPayCallbackResult> ProcessCallbackAsync(IEnumerable<KeyValuePair<string, string?>> query)
        {
            if (!IsConfigured) return new(VnPayCallbackStatus.NotConfigured, "Chưa cấu hình cổng VNPay.");

            var data = query.GroupBy(p => p.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
            string? Get(string key) => data.TryGetValue(key, out var v) ? v : null;

            if (!VnPaySigner.Verify(data, _options.HashSecret) || Get("vnp_TmnCode") != _options.TmnCode)
            {
                _logger.LogWarning("VNPay: dữ liệu trả về sai chữ ký, mã tham chiếu {TxnRef}", Get("vnp_TxnRef"));
                return new(VnPayCallbackStatus.InvalidSignature, "Dữ liệu trả về từ VNPay không hợp lệ (sai chữ ký). Tiền chưa được cộng vào ví.");
            }

            var txnRef = Get("vnp_TxnRef");
            if (string.IsNullOrEmpty(txnRef)) return new(VnPayCallbackStatus.NotFound, "Không tìm thấy giao dịch nạp tiền.");
            var responseCode = Get("vnp_ResponseCode");
            var transactionStatus = Get("vnp_TransactionStatus");
            bool success = responseCode == "00" && (transactionStatus == null || transactionStatus == "00");
            return await SettleAsync(txnRef, success, data, responseCode);
        }

        /// <summary>
        /// Ghi kết quả VNPay đã xác nhận (trang trả về, IPN hoặc hỏi lại) vào lần nạp, thành công thì cộng tiền vào ví.
        /// Dữ liệu <paramref name="data"/> phải được kiểm tra chữ ký trước khi gọi hàm này.
        /// </summary>
        private async Task<VnPayCallbackResult> SettleAsync(string txnRef, bool success, IReadOnlyDictionary<string, string?> data, string? responseCode)
        {
            string? Get(string key) => data.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v : null;

            // Trang trả về, IPN và job hỏi lại có thể tới cùng lúc: khóa dòng để chỉ 1 bên cộng tiền
            await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                var topUp = (await _db.VnPayTopUps
                        .FromSqlInterpolated($"SELECT * FROM VnPayTopUps WITH (UPDLOCK, ROWLOCK) WHERE TxnRef = {txnRef}")
                        .ToListAsync())
                    .SingleOrDefault();
                if (topUp == null) return new(VnPayCallbackStatus.NotFound, "Không tìm thấy giao dịch nạp tiền.");

                if (!long.TryParse(Get("vnp_Amount"), NumberStyles.None, CultureInfo.InvariantCulture, out var vnpAmount) || vnpAmount != topUp.Amount * 100)
                {
                    _logger.LogWarning("VNPay: số tiền không khớp, mã tham chiếu {TxnRef}: {VnpAmount} / {Amount}", txnRef, vnpAmount, topUp.Amount);
                    return new(VnPayCallbackStatus.InvalidAmount, "Số tiền VNPay trả về không khớp với yêu cầu nạp. Tiền chưa được cộng vào ví.", topUp);
                }

                // Đã cộng tiền thì không cộng nữa. Đã ghi thất bại / hết hạn mà VNPay báo lại là ĐÃ TRẢ TIỀN thì vẫn cộng:
                // khách đã mất tiền, bỏ qua là mất luôn khoản này.
                if (topUp.Status == VnPayTopUpStatus.Succeeded || (topUp.Status == VnPayTopUpStatus.Failed && !success))
                    return AlreadyProcessed(topUp);

                topUp.ResponseCode = Trim(responseCode, 10);
                topUp.TransactionStatus = Trim(Get("vnp_TransactionStatus"), 10);
                topUp.VnpTransactionNo = Trim(Get("vnp_TransactionNo"), 30);
                topUp.BankCode = Trim(Get("vnp_BankCode"), 30);
                topUp.CompletedAt = UtcNow;

                if (!success)
                {
                    topUp.Status = VnPayTopUpStatus.Failed;
                    await _db.SaveChangesAsync();
                    await tx.CommitAsync();
                    _logger.LogInformation("VNPay: nạp tiền thất bại, mã tham chiếu {TxnRef}, mã lỗi {Code} / {Status}", txnRef, responseCode, topUp.TransactionStatus);
                    return new(VnPayCallbackStatus.PaymentFailed, $"Nạp tiền qua VNPay không thành công: {DescribeFailure(topUp)}", topUp);
                }

                // Cộng tiền vào ví trong cùng transaction (BankService dùng transaction đang mở)
                var account = await _bank.EnsureAccountAsync(topUp.UserId);
                var note = $"Nạp tiền qua VNPay · Mã GD VNPay {topUp.VnpTransactionNo ?? "-"} · Mã tham chiếu {topUp.TxnRef}";
                var txn = await _bank.TransferAsync(null, account.Id, topUp.Amount, BankTransactionType.Deposit, null, note);

                topUp.Status = VnPayTopUpStatus.Succeeded;
                topUp.BankTransactionId = txn.Id;
                await _db.SaveChangesAsync();
                await tx.CommitAsync();

                _logger.LogInformation("VNPay: đã cộng {Amount} ₫ vào ví, mã tham chiếu {TxnRef}, mã GD VNPay {TransactionNo}", topUp.Amount, txnRef, topUp.VnpTransactionNo);
                return new(VnPayCallbackStatus.Succeeded,
                    $"Nạp thành công {Money.Vnd(topUp.Amount)} qua VNPay. Số dư mới: {Money.Vnd(txn.ToBalanceAfter)}.", topUp, txn.ToBalanceAfter);
            }
            catch (Exception ex) when (ex is BankException or DbUpdateException)
            {
                _logger.LogError(ex, "VNPay: lỗi khi ghi nhận kết quả, mã tham chiếu {TxnRef}", txnRef);
                _db.ChangeTracker.Clear();
                return new(VnPayCallbackStatus.Error, "Có lỗi khi ghi nhận kết quả nạp tiền. Vui lòng thử lại hoặc liên hệ Chủ sân.");
            }
        }

        private static VnPayCallbackResult AlreadyProcessed(VnPayTopUp topUp) => new(VnPayCallbackStatus.AlreadyProcessed,
            topUp.Status == VnPayTopUpStatus.Succeeded
                ? $"Giao dịch nạp {Money.Vnd(topUp.Amount)} qua VNPay đã được cộng vào ví trước đó."
                : $"Giao dịch nạp tiền qua VNPay không thành công: {DescribeFailure(topUp)}", topUp);

        // ===================== Hỏi lại VNPay =====================

        public async Task<VnPayCallbackResult> ReconcileAsync(long topUpId, string? userId = null, CancellationToken cancellationToken = default)
        {
            if (!IsConfigured) return new(VnPayCallbackStatus.NotConfigured, "Chưa cấu hình cổng VNPay.");

            var topUp = await _db.VnPayTopUps.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == topUpId && (userId == null || t.UserId == userId), cancellationToken);
            if (topUp == null) return new(VnPayCallbackStatus.NotFound, "Không tìm thấy giao dịch nạp tiền.");
            if (!topUp.NeedsCheck) return AlreadyProcessed(topUp);

            var response = await QueryAsync(topUp, cancellationToken);
            var outcome = VnPayQuery.Evaluate(response, _options.TmnCode, _options.HashSecret, topUp.TxnRef);

            if (outcome == VnPayQueryOutcome.Paid) return await SettleAsync(topUp.TxnRef, true, response, "00");
            // vnp_ResponseCode của câu trả lời nói về câu hỏi, không phải lý do thanh toán lỗi: lý do nằm ở vnp_TransactionStatus
            if (outcome == VnPayQueryOutcome.Failed) return await SettleAsync(topUp.TxnRef, false, response, null);

            bool confirmed = outcome == VnPayQueryOutcome.NotPaid;
            if (!confirmed)
            {
                response.TryGetValue("vnp_ResponseCode", out var code);
                response.TryGetValue("vnp_Message", out var message);
                _logger.LogWarning("VNPay: chưa truy vấn được kết quả, mã tham chiếu {TxnRef}, mã trả lời {Code} {Message}", topUp.TxnRef, code, message);
            }

            var now = UtcNow;
            if (now >= topUp.ExpiresAt.AddMinutes(ExpireGraceMinutes))
            {
                // Quá hạn thì link không trả tiền được nữa nên chuyển Hết hạn. VNPay chưa xác nhận thì để trống TransactionStatus để còn hỏi lại:
                // khách có thể đã trả tiền rồi. Chỉ đổi khi vẫn chưa có kết quả: trang trả về / IPN có thể vừa cộng tiền trong lúc app đang hỏi VNPay
                var transactionStatus = confirmed ? NotCompleted : null;
                await _db.VnPayTopUps
                    .Where(t => t.Id == topUp.Id && (t.Status == VnPayTopUpStatus.Pending || t.Status == VnPayTopUpStatus.Expired))
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(t => t.Status, VnPayTopUpStatus.Expired)
                        .SetProperty(t => t.TransactionStatus, transactionStatus)
                        .SetProperty(t => t.CompletedAt, t => t.CompletedAt ?? now), cancellationToken);
                if (confirmed)
                    return new(VnPayCallbackStatus.Expired, "Lần nạp này đã hết hạn và VNPay không ghi nhận thanh toán nào. Bạn có thể tạo lần nạp mới.", topUp);
            }

            return confirmed
                ? new(VnPayCallbackStatus.StillPending, "VNPay chưa ghi nhận thanh toán cho lần nạp này.", topUp)
                : new(VnPayCallbackStatus.Unverified, "VNPay chưa trả lời được kết quả của lần nạp này, vui lòng thử lại sau ít phút.", topUp);
        }

        /// <summary>Gọi API querydr. Lỗi mạng hoặc trả lời không đọc được thì trả về rỗng (coi như chưa biết kết quả).</summary>
        private async Task<Dictionary<string, string?>> QueryAsync(VnPayTopUp topUp, CancellationToken cancellationToken)
        {
            var request = VnPayQuery.BuildRequest(_options.TmnCode, _options.HashSecret, topUp.TxnRef, CreateDateOf(topUp.TxnRef), VnpDate(UtcNow));
            try
            {
                using var content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
                using var response = await _http.CreateClient(HttpClientName).PostAsync(_options.QueryUrl, content, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    _logger.LogWarning("VNPay: API truy vấn giao dịch trả về HTTP {StatusCode}", (int)response.StatusCode);
                return VnPayQuery.ParseResponse(await response.Content.ReadAsStringAsync(cancellationToken));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("VNPay: không gọi được API truy vấn giao dịch ({Error})", ex.Message);
                return new();
            }
        }

        public Task<List<long>> GetIdsToCheckAsync(CancellationToken cancellationToken = default)
        {
            var recheckFrom = UtcNow.AddDays(-RecheckDays);
            return _db.VnPayTopUps
                .Where(t => t.Status == VnPayTopUpStatus.Pending
                    || (t.Status == VnPayTopUpStatus.Expired && t.TransactionStatus == null && t.CreatedAt > recheckFrom))
                .OrderBy(t => t.Id)
                .Select(t => t.Id)
                .ToListAsync(cancellationToken);
        }

        public Task<List<long>> GetPendingIdsAsync(string userId, CancellationToken cancellationToken = default) =>
            _db.VnPayTopUps
                .Where(t => t.UserId == userId && t.Status == VnPayTopUpStatus.Pending)
                .Select(t => t.Id)
                .ToListAsync(cancellationToken);

        public Task<List<VnPayTopUp>> GetRecentTopUpsAsync(string userId, int take) =>
            _db.VnPayTopUps.AsNoTracking()
                .Where(t => t.UserId == userId)
                .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
                .Take(take)
                .ToListAsync();

        private static string? Trim(string? value, int max) => value == null ? null : value.Length > max ? value[..max] : value;

        /// <summary>Lý do một lần nạp thất bại: theo mã lỗi khi khách quay về, hoặc theo trạng thái giao dịch khi app tự hỏi lại VNPay.</summary>
        public static string DescribeFailure(VnPayTopUp topUp) => !string.IsNullOrEmpty(topUp.ResponseCode)
            ? DescribeResponse(topUp.ResponseCode)
            : topUp.TransactionStatus switch
            {
                NotCompleted => "Bạn chưa hoàn tất thanh toán trước khi hết hạn.",
                "02" => "Giao dịch bị lỗi tại VNPay.",
                "04" => "Ngân hàng đã trừ tiền nhưng VNPay chưa ghi nhận thành công, vui lòng liên hệ VNPay để được hoàn lại.",
                "07" => "Giao dịch bị nghi ngờ gian lận, vui lòng liên hệ VNPay.",
                _ => "Không rõ kết quả."
            };

        /// <summary>Ý nghĩa mã vnp_ResponseCode (theo bảng mã lỗi của VNPay).</summary>
        public static string DescribeResponse(string? code) => code switch
        {
            "00" => "Giao dịch thành công.",
            "07" => "Giao dịch bị nghi ngờ gian lận, vui lòng liên hệ VNPay.",
            "09" => "Thẻ / tài khoản chưa đăng ký dịch vụ Internet Banking.",
            "10" => "Xác thực thông tin thẻ / tài khoản sai quá 3 lần.",
            "11" or "15" => "Đã hết thời gian chờ thanh toán.",
            "12" => "Thẻ / tài khoản bị khóa.",
            "13" => "Nhập sai mã OTP.",
            "24" => "Bạn đã hủy giao dịch.",
            "51" => "Tài khoản không đủ số dư.",
            "65" => "Vượt quá hạn mức giao dịch trong ngày.",
            "75" => "Ngân hàng đang bảo trì.",
            "79" => "Nhập sai mật khẩu thanh toán quá số lần quy định.",
            null or "" => "Không rõ kết quả.",
            _ => $"Giao dịch không thành công (mã {code})."
        };
    }
}
