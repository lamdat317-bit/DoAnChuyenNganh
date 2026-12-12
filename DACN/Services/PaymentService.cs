using System.Data;
using System.Security.Cryptography;
using System.Text;
using DACN.Data;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace DACN.Services
{
    public record PaymentResult(bool Success, string Message)
    {
        /// <summary>Thất bại vì ví không đủ tiền (giao diện gợi ý nạp thêm).</summary>
        public bool InsufficientFunds { get; init; }
        public long Shortfall { get; init; }
        /// <summary>Mã OTP giả lập để hiển thị trên màn hình (chỉ có khi xin mã).</summary>
        public string? Otp { get; init; }
        public DateTime? OtpExpiresAtUtc { get; init; }
        /// <summary>Số tiền hoàn vào ví (khi hủy).</summary>
        public long RefundAmount { get; init; }
        public long? TransactionId { get; init; }

        public static PaymentResult Fail(string message) => new(false, message);
    }

    /// <summary>Thông tin xem trước khi hủy: được hoàn bao nhiêu.</summary>
    public record CancelPreview(bool CanCancel, string? BlockReason, bool IsPaid, int RefundPercent, long PaidAmount, long RefundAmount)
    {
        /// <summary>Tiền dịch vụ của cả nhóm sẽ chuyển sang đơn còn lại (không tính vào PaidAmount).</summary>
        public long MovedServices { get; init; }
    }

    public interface IPaymentService
    {
        /// <summary>Sinh OTP 6 số (hết hạn sau <see cref="PaymentPolicy.OtpMinutes"/> phút) để xác nhận thanh toán đơn.</summary>
        Task<PaymentResult> RequestPaymentOtpAsync(int bookingId, string userId);

        /// <summary>Kiểm tra OTP rồi trừ ví khách, cộng ví chủ sân, chuyển đơn sang ĐÃ THANH TOÁN (1 transaction).</summary>
        Task<PaymentResult> ConfirmPaymentAsync(int bookingId, string userId, string? otp);

        /// <summary>Khách / chủ sân / Admin hủy đơn; đơn đã thanh toán bằng ví thì hoàn tiền tự động theo chính sách.</summary>
        Task<PaymentResult> CancelBookingAsync(int bookingId, string userId, string? reason);

        /// <summary>
        /// Chủ sân hoàn khoản đang "Chờ hoàn tiền" của đơn đã trả bằng ví (trước đó ví Chủ sân thiếu tiền nên chưa hoàn tự động):
        /// chuyển tiền thật từ ví Chủ sân sang ví khách rồi đánh dấu đã hoàn.
        /// </summary>
        Task<PaymentResult> RefundToWalletAsync(int bookingId, string staffUserId, string? note);

        /// <summary>Tính trước số tiền được hoàn nếu hủy ngay bây giờ (cho popup xác nhận).</summary>
        Task<CancelPreview> PreviewCancelAsync(int bookingId, string userId);

        /// <summary>Các đơn được thanh toán chung 1 lần với đơn này (đơn đặt nhiều sân cùng mã nhóm).</summary>
        Task<List<Models.Booking>> GetPayableGroupAsync(Models.Booking lead, string userId);
    }

    public partial class PaymentService : IPaymentService
    {
        private readonly ApplicationDbContext _db;
        private readonly IBankService _bank;
        private readonly IMemoryCache _cache;
        private readonly INotificationService _notifications;
        private readonly ILogger<PaymentService> _logger;
        private readonly TimeProvider _clock;

        public PaymentService(ApplicationDbContext db, IBankService bank, IMemoryCache cache,
            INotificationService notifications, ILogger<PaymentService> logger, TimeProvider? clock = null)
        {
            _db = db;
            _bank = bank;
            _cache = cache;
            _notifications = notifications;
            _logger = logger;
            _clock = clock ?? TimeProvider.System;
        }

        private DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;
        private DateTime LocalNow => _clock.GetLocalNow().DateTime;

        // ===================== OTP giả lập =====================

        private sealed class OtpEntry
        {
            public required byte[] Hash { get; init; }
            public required DateTime ExpiresAtUtc { get; init; }
            public int Attempts { get; set; }
        }

        private static string OtpKey(int bookingId, string userId) => $"pay-otp:{bookingId}:{userId}";
        private static byte[] HashOtp(string otp) => SHA256.HashData(Encoding.UTF8.GetBytes(otp));

        /// <summary>
        /// Các đơn được thanh toán chung với đơn <paramref name="lead"/>: đơn lẻ → chính nó;
        /// đơn đặt nhiều sân (có mã nhóm) → mọi đơn cùng nhóm của khách còn đang chờ thanh toán.
        /// </summary>
        public async Task<List<Models.Booking>> GetPayableGroupAsync(Models.Booking lead, string userId)
        {
            if (string.IsNullOrEmpty(lead.GroupCode)) return new List<Models.Booking> { lead };
            var members = await _db.Bookings.AsNoTracking()
                .Include(b => b.Court)
                .Where(b => b.GroupCode == lead.GroupCode && b.CustomerId == userId)
                .OrderBy(b => b.Id)
                .ToListAsync();
            var payable = members.Where(m => PayBlockReason(m, userId) == null).ToList();
            return payable.Count > 0 ? payable : new List<Models.Booking> { lead };
        }

        public async Task<PaymentResult> RequestPaymentOtpAsync(int bookingId, string userId)
        {
            var b = await _db.Bookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bookingId);
            var problem = PayBlockReason(b, userId);
            if (problem != null) return PaymentResult.Fail(problem);

            // Đơn đặt nhiều sân: 1 mã OTP thanh toán cho cả nhóm
            var group = await GetPayableGroupAsync(b!, userId);

            // Báo thiếu tiền ngay từ bước xin mã cho khách đỡ mất công
            var account = await _bank.EnsureAccountAsync(userId);
            var amount = group.Sum(x => Money.ToVnd(x.TotalAmount));
            if (account.Balance < amount)
                return InsufficientResult(account.Balance, amount);

            var otp = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            var expires = UtcNow.AddMinutes(PaymentPolicy.OtpMinutes);
            _cache.Set(OtpKey(bookingId, userId), new OtpEntry { Hash = HashOtp(otp), ExpiresAtUtc = expires },
                absoluteExpiration: new DateTimeOffset(expires, TimeSpan.Zero));

            // OTP giả lập: in ra console (thay cho SMS) và trả về để hiện trên màn hình
            _logger.LogWarning("[OTP GIẢ LẬP] Đơn #BK-{BookingId}: mã {Otp}, hết hạn {Expires:HH:mm:ss} UTC", bookingId, otp, expires);
            return new PaymentResult(true, $"Mã OTP đã được gửi. Mã có hiệu lực {PaymentPolicy.OtpMinutes} phút.")
            {
                Otp = otp,
                OtpExpiresAtUtc = expires
            };
        }

        /// <summary>Kiểm tra OTP; đúng thì xóa luôn (mỗi mã dùng 1 lần).</summary>
        private string? VerifyOtp(int bookingId, string userId, string? otp)
        {
            var key = OtpKey(bookingId, userId);
            if (!_cache.TryGetValue(key, out OtpEntry? entry) || entry == null || entry.ExpiresAtUtc <= UtcNow)
            {
                _cache.Remove(key);
                return "Mã OTP đã hết hạn hoặc chưa được gửi. Vui lòng bấm \"Gửi mã OTP\" để lấy mã mới.";
            }
            var input = (otp ?? "").Trim();
            if (input.Length != 6 || !input.All(char.IsDigit) || !CryptographicOperations.FixedTimeEquals(entry.Hash, HashOtp(input)))
            {
                entry.Attempts++;
                if (entry.Attempts >= PaymentPolicy.OtpMaxAttempts)
                {
                    _cache.Remove(key);
                    return $"Nhập sai OTP quá {PaymentPolicy.OtpMaxAttempts} lần. Vui lòng lấy mã mới.";
                }
                return $"Mã OTP không đúng (còn {PaymentPolicy.OtpMaxAttempts - entry.Attempts} lần thử).";
            }
            _cache.Remove(key);
            return null;
        }

        // ===================== Thanh toán =====================

        /// <summary>Lý do không thanh toán được (null = được).</summary>
        private string? PayBlockReason(Models.Booking? b, string userId)
        {
            if (b == null || b.CustomerId != userId || b.IsCounterBooking) return "Không tìm thấy đơn đặt sân của bạn.";
            if (b.PaymentStatus == PaymentStatus.Paid) return $"Đơn #BK-{b.Id} đã được thanh toán.";
            if (b.Status == BookingStatus.Cancelled) return $"Đơn #BK-{b.Id} đã bị hủy, không thể thanh toán.";
            if (b.Status != BookingStatus.Pending || b.PaymentStatus != PaymentStatus.Unpaid)
                return $"Đơn #BK-{b.Id} không ở trạng thái chờ thanh toán.";
            if (b.CreatedAt < UtcNow.AddMinutes(-PaymentPolicy.HoldMinutes))
                return $"Đơn #BK-{b.Id} đã quá {PaymentPolicy.HoldMinutes} phút giữ chỗ. Vui lòng đặt lại.";
            // Trả tiền sau giờ bắt đầu thì không tự hủy được nữa, khách mất tiền cho phần giờ đã trôi qua
            if (BookingRules.StartsAt(b) <= LocalNow)
                return $"Đơn #BK-{b.Id} đã tới giờ chơi nên không thanh toán online được nữa. Nếu bạn đang ở sân, hãy trả tiền tại quầy.";
            return null;
        }

        private static PaymentResult InsufficientResult(long balance, long amount) =>
            new(false, $"Số dư ví không đủ: còn {Money.Vnd(balance)}, cần {Money.Vnd(amount)}. Vui lòng nạp thêm {Money.Vnd(amount - balance)}.")
            {
                InsufficientFunds = true,
                Shortfall = amount - balance
            };

        public async Task<PaymentResult> ConfirmPaymentAsync(int bookingId, string userId, string? otp)
        {
            var otpError = VerifyOtp(bookingId, userId, otp);
            if (otpError != null) return PaymentResult.Fail(otpError);

            // Tạo ví trước (ngoài transaction) nếu chưa có
            var customerAccount = await _bank.EnsureAccountAsync(userId);

            await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                // Khóa dòng booking: bấm "Xác nhận" 2 lần / job hủy giữ chỗ chạy cùng lúc đều phải chờ
                // Đơn đặt nhiều sân: khóa cả nhóm và thanh toán luôn các đơn còn chờ thanh toán
                var (locked, group) = await LockOrderAsync(bookingId);
                var problem = PayBlockReason(locked, userId);
                if (problem != null) return PaymentResult.Fail(problem);
                var b = locked!;
                var members = group.Where(m => m.Id == b.Id || PayBlockReason(m, userId) == null).ToList();

                var ownerId = await _db.Courts.Where(c => c.Id == b.CourtId).Select(c => c.Facility!.OwnerId).FirstAsync();
                var ownerAccount = await _bank.EnsureAccountAsync(ownerId);
                var amount = members.Sum(m => Money.ToVnd(m.TotalAmount));

                // Kiểm tra đủ tiền cho cả nhóm trước khi trừ (để báo đúng số tiền cần nạp thêm)
                var balance = await _db.BankAccounts.Where(a => a.Id == customerAccount.Id).Select(a => a.Balance).FirstAsync();
                if (balance < amount) return InsufficientResult(balance, amount);

                var now = UtcNow;
                Models.BankTransaction? lastTxn = null;
                var txnIds = new List<long>();
                foreach (var m in members)
                {
                    var memberId = m.Id;
                    var txn = await _bank.TransferAsync(customerAccount.Id, ownerAccount.Id, Money.ToVnd(m.TotalAmount), BankTransactionType.Payment,
                        memberId, members.Count > 1 ? $"Thanh toán đơn #BK-{memberId} (nhóm {m.GroupCode})" : $"Thanh toán đơn #BK-{memberId}");
                    lastTxn = txn;
                    txnIds.Add(txn.Id);

                    await _db.Bookings.Where(x => x.Id == memberId).ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.Status, BookingStatus.Confirmed)
                        .SetProperty(x => x.PaymentStatus, PaymentStatus.Paid)
                        .SetProperty(x => x.PaidAt, now)
                        .SetProperty(x => x.PaymentMethod, "Ví DatSan247")
                        .SetProperty(x => x.PaymentTransactionRef, $"GD{txn.Id}"));

                    // Sắp tới giờ chơi: mail vé gửi ngay bên dưới đã đủ thông tin → đánh dấu đã nhắc để không gửi thêm mail "nhắc lịch" trùng
                    if (BookingRules.StartsAt(m) - LocalNow <= TimeSpan.FromHours(BookingLifecycleService.ReminderHours))
                    {
                        await _db.Bookings.Where(x => x.Id == memberId && x.ReminderSentAt == null)
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReminderSentAt, now));
                    }
                }

                await tx.CommitAsync();

                var codes = string.Join(", ", members.Select(m => $"#BK-{m.Id}"));
                var gdText = string.Join(", ", txnIds.Select(id => $"#{id}"));
                await NotifySafeAsync(async () => await _notifications.NotifyFacilityOwnerAsync(await FacilityIdOf(b.CourtId),
                    members.Count > 1 ? $"Đơn nhóm {b.GroupCode} ({members.Count} sân) đã thanh toán qua ví" : $"Đơn #BK-{bookingId} đã thanh toán qua ví",
                    $"{b.CustomerName} đã thanh toán {Money.Vnd(amount)} cho {codes}. Tiền đã vào ví của bạn (GD {gdText}).",
                    $"/Owner/Facility/Bookings?q={(members.Count > 1 ? b.GroupCode : bookingId.ToString())}", "bi-wallet2", "green"));

                // Gửi vé điện tử cho khách (thông báo trên web + email thật nếu Admin đã cấu hình SMTP)
                await NotifySafeAsync(async () =>
                {
                    var courtIds = members.Select(m => m.CourtId).Distinct().ToList();
                    var places = await _db.Courts.Where(c => courtIds.Contains(c.Id))
                        .Select(c => new { c.Id, Court = c.Name, Facility = c.Facility!.Name, c.Facility.Address })
                        .ToListAsync();
                    var place = places.First(p => p.Id == b.CourtId);
                    var tickets = string.Join("; ", members.Select(m =>
                        $"{places.First(p => p.Id == m.CourtId).Court} {m.BookingDate:dd/MM/yyyy} {BookingRules.Hm(m.StartTime)}–{BookingRules.Hm(m.EndTime)} (mã vé {TicketCode.Pretty(m.CheckInCode)})"));
                    await _notifications.NotifyUserAsync(userId,
                        members.Count > 1 ? $"Đặt {members.Count} sân thành công · Nhóm {b.GroupCode}" : $"Đặt sân thành công · Vé #BK-{bookingId}",
                        $"{place.Facility} · {tickets}. " +
                        $"Đã thanh toán {Money.Vnd(amount)} qua ví (GD {gdText}). " +
                        $"Đưa mã vé cho nhân viên sân khi đến. Địa chỉ: {place.Address}",
                        $"/Booking/Confirmation?bookingId={bookingId}", "bi-ticket-perforated", "green", sendEmail: true);
                });

                return new PaymentResult(true, (members.Count > 1 ? $"Thanh toán thành công {members.Count} sân, tổng {Money.Vnd(amount)}!" : $"Thanh toán thành công {Money.Vnd(amount)}!")
                    + $" Số dư còn lại: {Money.Vnd(lastTxn?.FromBalanceAfter ?? 0)}.")
                {
                    TransactionId = lastTxn?.Id
                };
            }
            catch (InsufficientFundsException ex)
            {
                return InsufficientResult(ex.Balance, ex.Required);
            }
            catch (BankException ex)
            {
                return PaymentResult.Fail(ex.Message);
            }
            catch (Exception ex) when (IsDeadlock(ex))
            {
                _logger.LogWarning(ex, "Xung đột khóa khi thanh toán đơn {BookingId}", bookingId);
                return PaymentResult.Fail(BusyMessage);
            }
        }

        private const string BusyMessage = "Đơn đang được xử lý ở nơi khác nên chưa thực hiện được. Vui lòng thử lại.";

        /// <summary>SQL Server chọn giao dịch này làm nạn nhân deadlock (1205): mọi thay đổi đã được hoàn tác.</summary>
        private static bool IsDeadlock(Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
                if (e is Microsoft.Data.SqlClient.SqlException { Number: 1205 }) return true;
            return false;
        }

        /// <summary>
        /// SELECT ... WITH (UPDLOCK, ROWLOCK): giữ khóa dòng booking tới hết transaction, trả về dữ liệu mới nhất.
        /// Đơn thuộc nhóm nhiều sân thì khóa cả nhóm trong 1 câu lệnh: thanh toán và hủy cùng khóa theo 1 cách nên không chờ vòng nhau.
        /// </summary>
        private async Task<(Models.Booking? Booking, List<Models.Booking> Group)> LockOrderAsync(int bookingId)
        {
            // Mã nhóm và khách không đổi sau khi tạo đơn nên đọc trước khi khóa là an toàn
            var key = await _db.Bookings.AsNoTracking().Where(x => x.Id == bookingId)
                .Select(x => new { x.GroupCode, x.CustomerId }).FirstOrDefaultAsync();
            if (key == null) return (null, new List<Models.Booking>());

            var query = string.IsNullOrEmpty(key.GroupCode)
                ? _db.Bookings.FromSqlInterpolated($"SELECT * FROM Bookings WITH (UPDLOCK, ROWLOCK) WHERE Id = {bookingId}")
                : _db.Bookings.FromSqlInterpolated($"SELECT * FROM Bookings WITH (UPDLOCK, ROWLOCK) WHERE GroupCode = {key.GroupCode} AND CustomerId = {key.CustomerId}");
            var group = (await query.AsNoTracking().ToListAsync()).OrderBy(x => x.Id).ToList();
            return (group.FirstOrDefault(x => x.Id == bookingId), group);
        }

        /// <summary>Tiền đã chuyển xong (đã commit): lỗi gửi thông báo không được làm nghiệp vụ báo thất bại.</summary>
        private async Task NotifySafeAsync(Func<Task> send)
        {
            try { await send(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Không gửi được thông báo sau giao dịch ví."); }
        }

        private Task<int> FacilityIdOf(int courtId) =>
            _db.Courts.Where(c => c.Id == courtId).Select(c => c.FacilityId).FirstAsync();
    }
}
