using System.Data;
using System.Globalization;
using System.Security.Cryptography;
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
        /// <paramref name="callbackUrl"/>: URL tuyệt đối VNPay chuyển khách về; <paramref name="appReturnUrl"/>: trang nội bộ quay lại sau khi nạp.
        /// </summary>
        Task<string> CreateTopUpUrlAsync(string userId, long amount, string clientIp, string callbackUrl, string? appReturnUrl);

        /// <summary>
        /// Xử lý dữ liệu VNPay gửi về (trang trả về hoặc IPN): kiểm tra chữ ký, số tiền, rồi cộng tiền vào ví đúng 1 lần.
        /// </summary>
        Task<VnPayCallbackResult> ProcessCallbackAsync(IEnumerable<KeyValuePair<string, string?>> query);

        Task<List<VnPayTopUp>> GetRecentTopUpsAsync(string userId, int take);
    }

    /// <summary>
    /// Nạp tiền vào ví ảo qua cổng thanh toán VNPay (mặc định môi trường sandbox: thẻ test, tiền giả).
    /// Luồng: tạo VnPayTopUp Pending → chuyển khách sang VNPay → VNPay chuyển khách về /Wallet/VnPayReturn
    /// và gọi IPN /api/vnpay/ipn → kiểm tra chữ ký → cộng tiền bằng <see cref="IBankService"/> (giao dịch Deposit).
    /// </summary>
    public class VnPayService : IVnPayService
    {
        private readonly ApplicationDbContext _db;
        private readonly IBankService _bank;
        private readonly VnPayOptions _options;
        private readonly TimeProvider _time;
        private readonly ILogger<VnPayService> _logger;

        public VnPayService(ApplicationDbContext db, IBankService bank, IOptions<VnPayOptions> options, TimeProvider time, ILogger<VnPayService> logger)
        {
            _db = db;
            _bank = bank;
            _options = options.Value;
            _time = time;
            _logger = logger;
        }

        public bool IsConfigured => _options.IsConfigured;

        // Môi trường test của VNPay: sandbox.vnpayment.vn (cũ) hoặc *.vnpaytest.vn (mới)
        public bool IsSandbox => _options.PaymentUrl.Contains("sandbox", StringComparison.OrdinalIgnoreCase)
                                 || _options.PaymentUrl.Contains("vnpaytest", StringComparison.OrdinalIgnoreCase);

        public int ExpireMinutes => _options.ExpireMinutes;

        /// <summary>VNPay yêu cầu ngày giờ theo GMT+7 (Việt Nam không có giờ mùa hè nên cộng thẳng 7 tiếng).</summary>
        private DateTime VietnamNow => _time.GetUtcNow().UtcDateTime.AddHours(7);

        public async Task<string> CreateTopUpUrlAsync(string userId, long amount, string clientIp, string callbackUrl, string? appReturnUrl)
        {
            if (!IsConfigured) throw new BankException("Chưa cấu hình cổng VNPay.");
            if (amount < PaymentPolicy.MinDeposit || amount > PaymentPolicy.MaxDeposit)
                throw new BankException($"Số tiền nạp phải từ {PaymentPolicy.MinDeposit:N0} ₫ đến {PaymentPolicy.MaxDeposit:N0} ₫.");

            var account = await _bank.EnsureAccountAsync(userId);
            var now = VietnamNow;

            VnPayTopUp topUp = null!;
            for (int attempt = 0; ; attempt++)
            {
                topUp = new VnPayTopUp
                {
                    // 12 số ngày giờ + 6 số ngẫu nhiên: không trùng trong ngày như VNPay yêu cầu
                    TxnRef = now.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture) + RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6"),
                    UserId = userId,
                    Amount = amount,
                    Status = VnPayTopUpStatus.Pending,
                    ReturnUrl = appReturnUrl?.Length > 500 ? null : appReturnUrl,
                    CreatedAt = _time.GetUtcNow().UtcDateTime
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

            var parameters = new Dictionary<string, string?>
            {
                ["vnp_Version"] = "2.1.0",
                ["vnp_Command"] = "pay",
                ["vnp_TmnCode"] = _options.TmnCode,
                ["vnp_Amount"] = (amount * 100).ToString(CultureInfo.InvariantCulture), // VNPay tính theo đơn vị 1/100 đồng
                ["vnp_CurrCode"] = "VND",
                ["vnp_TxnRef"] = topUp.TxnRef,
                // Tiếng Việt không dấu, không ký tự đặc biệt (theo tài liệu VNPay)
                ["vnp_OrderInfo"] = $"Nap tien vao vi DatSan247 tai khoan {account.AccountNo} so tien {amount}",
                ["vnp_OrderType"] = "other",
                ["vnp_Locale"] = "vn",
                ["vnp_ReturnUrl"] = callbackUrl,
                ["vnp_IpAddr"] = clientIp,
                ["vnp_CreateDate"] = now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
                ["vnp_ExpireDate"] = now.AddMinutes(_options.ExpireMinutes).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
            };

            _logger.LogInformation("VNPay: tạo yêu cầu nạp {Amount} ₫, mã tham chiếu {TxnRef}", amount, topUp.TxnRef);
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

            // Trang trả về và IPN có thể tới cùng lúc: khóa dòng để chỉ 1 bên cộng tiền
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

                if (topUp.Status != VnPayTopUpStatus.Pending)
                {
                    return new(VnPayCallbackStatus.AlreadyProcessed, topUp.Status == VnPayTopUpStatus.Succeeded
                        ? $"Giao dịch nạp {Money.Vnd(topUp.Amount)} qua VNPay đã được cộng vào ví trước đó."
                        : $"Giao dịch nạp tiền qua VNPay không thành công: {DescribeResponse(topUp.ResponseCode)}", topUp);
                }

                topUp.ResponseCode = Trim(responseCode, 10);
                topUp.TransactionStatus = Trim(transactionStatus, 10);
                topUp.VnpTransactionNo = Trim(Get("vnp_TransactionNo"), 30);
                topUp.BankCode = Trim(Get("vnp_BankCode"), 30);
                topUp.CompletedAt = _time.GetUtcNow().UtcDateTime;

                bool success = responseCode == "00" && (transactionStatus == null || transactionStatus == "00");
                if (!success)
                {
                    topUp.Status = VnPayTopUpStatus.Failed;
                    await _db.SaveChangesAsync();
                    await tx.CommitAsync();
                    _logger.LogInformation("VNPay: nạp tiền thất bại, mã tham chiếu {TxnRef}, mã lỗi {Code}", txnRef, responseCode);
                    return new(VnPayCallbackStatus.PaymentFailed, $"Nạp tiền qua VNPay không thành công: {DescribeResponse(responseCode)}", topUp);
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

        public Task<List<VnPayTopUp>> GetRecentTopUpsAsync(string userId, int take) =>
            _db.VnPayTopUps.AsNoTracking()
                .Where(t => t.UserId == userId)
                .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
                .Take(take)
                .ToListAsync();

        private static string? Trim(string? value, int max) => value == null ? null : value.Length > max ? value[..max] : value;

        /// <summary>Ý nghĩa mã vnp_ResponseCode (theo bảng mã lỗi của VNPay).</summary>
        public static string DescribeResponse(string? code) => code switch
        {
            "00" => "Giao dịch thành công.",
            "07" => "Giao dịch bị nghi ngờ gian lận, vui lòng liên hệ VNPay.",
            "09" => "Thẻ / tài khoản chưa đăng ký dịch vụ Internet Banking.",
            "10" => "Xác thực thông tin thẻ / tài khoản sai quá 3 lần.",
            "11" => "Đã hết thời gian chờ thanh toán.",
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
