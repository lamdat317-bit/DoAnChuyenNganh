using System.Data;
using System.Text.RegularExpressions;
using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using DACN.Services.Payout;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DACN.Services
{
    public record WithdrawalResult(bool Success, string Message, WalletWithdrawal? Withdrawal = null)
    {
        public static WithdrawalResult Fail(string message) => new(false, message);
    }

    public interface IWithdrawalService
    {
        /// <summary>
        /// Gửi yêu cầu rút: trừ ví ngay và giữ ở tài khoản SYSTEM. Mỗi người chỉ có 1 yêu cầu chưa xong.
        /// Bật cổng chi thì chuyển khoản ngay, không cần ai duyệt; tắt thì chờ Chủ sân tự chuyển khoản.
        /// </summary>
        Task<WithdrawalResult> RequestAsync(string userId, long amount, string? bankBin, string? bankAccountNo, string? bankAccountName);

        /// <summary>Người gửi tự hủy yêu cầu đang chờ, tiền về lại ví.</summary>
        Task<WithdrawalResult> CancelAsync(long id, string userId);

        /// <summary>Chủ sân xác nhận đã tự chuyển khoản bên ngoài.</summary>
        Task<WithdrawalResult> MarkPaidAsync(long id, string ownerId, string? note);

        /// <summary>Chủ sân từ chối (bắt buộc lý do), tiền về lại ví người gửi.</summary>
        Task<WithdrawalResult> RejectAsync(long id, string ownerId, string? reason);

        /// <summary>
        /// Hỏi cổng chi về một yêu cầu đang chuyển (chưa gửi lệnh thì gửi): tiền đã tới thì xác nhận, thất bại thì trả tiền về ví,
        /// chưa rõ kết quả thì giữ nguyên. Gọi lại nhiều lần hoặc cùng lúc vẫn an toàn.
        /// </summary>
        Task ProcessPayoutAsync(long id, CancellationToken cancellationToken = default);

        Task<List<long>> GetProcessingIdsAsync(CancellationToken cancellationToken = default);
        Task<List<WalletWithdrawal>> GetForUserAsync(string userId, int take);
        /// <summary>Các yêu cầu chưa xong: chờ Chủ sân và đang chuyển tự động.</summary>
        Task<List<WalletWithdrawal>> GetOpenAsync();
        Task<List<WalletWithdrawal>> GetProcessedAsync(int take);
    }

    /// <summary>
    /// Rút tiền từ ví. Phần mềm giữ tiền rồi chuyển khoản qua <see cref="IPayoutGateway"/>; cổng chi báo tiền đã tới thì tự xác nhận.
    /// Không có bước duyệt tay. Chỉ khi tắt cổng chi thì Chủ sân mới tự chuyển khoản rồi xác nhận.
    /// Mọi lần đổi trạng thái đều khóa dòng yêu cầu, nên bấm hai lần hoặc "Hủy" cùng lúc với "Đã chuyển" chỉ có một bên thành công.
    /// </summary>
    public class WithdrawalService : IWithdrawalService
    {
        private readonly ApplicationDbContext _db;
        private readonly IBankService _bank;
        private readonly INotificationService _notifications;
        private readonly IPayoutGateway _gateway;
        private readonly PayoutOptions _payout;
        private readonly ILogger<WithdrawalService> _logger;

        public WithdrawalService(ApplicationDbContext db, IBankService bank, INotificationService notifications,
            IPayoutGateway gateway, IOptions<PayoutOptions> payout, ILogger<WithdrawalService> logger)
        {
            _db = db;
            _bank = bank;
            _notifications = notifications;
            _gateway = gateway;
            _payout = payout.Value;
            _logger = logger;
        }

        /// <summary>Lỗi thông tin yêu cầu; null nếu hợp lệ.</summary>
        public static string? InputError(long amount, string? bankBin, string? accountNo, string? accountName)
        {
            if (amount is < PaymentPolicy.MinWithdrawal or > PaymentPolicy.MaxWithdrawal)
                return $"Số tiền rút phải từ {Money.Vnd(PaymentPolicy.MinWithdrawal)} đến {Money.Vnd(PaymentPolicy.MaxWithdrawal)}.";
            if (VietnamBanks.NameOf(bankBin) == null) return "Vui lòng chọn ngân hàng trong danh sách.";
            if (!Regex.IsMatch(accountNo?.Replace(" ", "") ?? "", @"^[0-9]{6,20}$")) return "Số tài khoản ngân hàng gồm 6 đến 20 chữ số.";
            if (string.IsNullOrWhiteSpace(accountName) || accountName.Trim().Length > 100) return "Vui lòng nhập tên chủ tài khoản (tối đa 100 ký tự).";
            return null;
        }

        public async Task<WithdrawalResult> RequestAsync(string userId, long amount, string? bankBin, string? bankAccountNo, string? bankAccountName)
        {
            if (InputError(amount, bankBin, bankAccountNo, bankAccountName) is { } error) return WithdrawalResult.Fail(error);

            var account = await _bank.EnsureAccountAsync(userId);
            var system = await _bank.GetSystemAccountAsync();
            var request = new WalletWithdrawal
            {
                UserId = userId,
                Amount = amount,
                BankBin = bankBin,
                BankName = VietnamBanks.NameOf(bankBin)!,
                BankAccountNo = bankAccountNo!.Replace(" ", ""),
                BankAccountName = bankAccountName!.Trim()
            };
            if (_payout.Enabled)
            {
                request.Status = WithdrawalStatus.Processing;
                request.PayoutRef = "RT" + Guid.NewGuid().ToString("N");
            }

            await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                try
                {
                    await AppLock.AcquireAsync(_db, $"withdrawal:{userId}");
                    if (await _db.WalletWithdrawals.AnyAsync(w => w.UserId == userId
                            && (w.Status == WithdrawalStatus.Pending || w.Status == WithdrawalStatus.Processing)))
                        return WithdrawalResult.Fail("Bạn đang có một yêu cầu rút tiền chưa xong. Hãy chờ kết quả của yêu cầu đó trước.");

                    var hold = await _bank.TransferAsync(account.Id, system.Id, amount, BankTransactionType.Withdrawal, null,
                        $"Giữ tiền chờ rút về {request.BankName}");
                    request.HoldTransactionId = hold.Id;
                    _db.WalletWithdrawals.Add(request);
                    await _db.SaveChangesAsync();
                    await tx.CommitAsync();
                }
                catch (InsufficientFundsException ex)
                {
                    return WithdrawalResult.Fail($"Số dư ví không đủ: còn {Money.Vnd(ex.Balance)}, cần {Money.Vnd(ex.Required)}.");
                }
                catch (Exception ex) when (ex is BankException or DbUpdateException or SqlException)
                {
                    _db.ChangeTracker.Clear();
                    _logger.LogWarning(ex, "Không tạo được yêu cầu rút tiền");
                    return WithdrawalResult.Fail(ex is BankException ? ex.Message : BusyMessage);
                }
            }

            if (_payout.Enabled)
                return new WithdrawalResult(true, $"Đã nhận yêu cầu rút {Money.Vnd(amount)}. Hệ thống đang tự chuyển khoản và sẽ báo cho bạn khi có kết quả.", request);

            await NotifySafeAsync(() => _notifications.NotifyOwnersAsync($"Yêu cầu rút {Money.Vnd(amount)} từ ví",
                $"Yêu cầu #{request.Id} đang chờ bạn chuyển khoản.", "/Admin/Bank/Withdrawals", "bi-box-arrow-up", "amber"));
            return new WithdrawalResult(true, $"Đã gửi yêu cầu rút {Money.Vnd(amount)}. Tiền được giữ lại trong lúc chờ Chủ sân chuyển khoản.", request);
        }

        public async Task<WithdrawalResult> CancelAsync(long id, string userId)
        {
            var result = await FinishAsync(id, WithdrawalStatus.Cancelled, userId, "Người yêu cầu tự hủy", onlyUserId: userId);
            return result.Success ? result with { Message = $"Đã hủy yêu cầu rút tiền. {Money.Vnd(result.Withdrawal!.Amount)} đã về lại ví." } : result;
        }

        public async Task<WithdrawalResult> MarkPaidAsync(long id, string ownerId, string? note)
        {
            var result = await FinishAsync(id, WithdrawalStatus.Paid, ownerId, note);
            if (!result.Success) return result;
            var w = result.Withdrawal!;
            await NotifyPaidAsync(w);
            return result with { Message = $"Đã xác nhận chuyển khoản {Money.Vnd(w.Amount)} cho yêu cầu #{w.Id}." };
        }

        public async Task<WithdrawalResult> RejectAsync(long id, string ownerId, string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return WithdrawalResult.Fail("Vui lòng ghi lý do từ chối để người yêu cầu biết cách sửa.");
            var result = await FinishAsync(id, WithdrawalStatus.Rejected, ownerId, reason);
            if (!result.Success) return result;
            var w = result.Withdrawal!;
            await NotifyReturnedAsync(w, "bị từ chối");
            return result with { Message = $"Đã từ chối yêu cầu #{w.Id}, tiền đã trả lại ví người yêu cầu." };
        }

        // ===================== Cổng chi =====================

        public async Task ProcessPayoutAsync(long id, CancellationToken cancellationToken = default)
        {
            var w = await _db.WalletWithdrawals.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            if (w is not { Status: WithdrawalStatus.Processing, PayoutRef: not null, BankBin: not null }) return;

            // Luôn hỏi trước, cổng khẳng định chưa nhận lệnh mới gửi: app tắt giữa chừng hay mất mạng lúc gửi thì không chuyển tiền hai lần
            var payout = await _gateway.QueryAsync(w.PayoutRef, cancellationToken);
            if (payout.State == PayoutState.NotFound)
                payout = await _gateway.SubmitAsync(new PayoutOrder(w.PayoutRef, w.Amount, w.BankBin, w.BankAccountNo, w.BankAccountName), cancellationToken);

            if (payout.State == PayoutState.Succeeded)
            {
                var result = await FinishAsync(id, WithdrawalStatus.Paid, null, payout.Detail == null ? null : $"Mã giao dịch {payout.Detail}", byGateway: true);
                if (result.Success) await NotifyPaidAsync(result.Withdrawal!);
            }
            else if (payout.State == PayoutState.Failed)
            {
                var result = await FinishAsync(id, WithdrawalStatus.Failed, null, payout.Detail ?? "Ngân hàng không chuyển được", byGateway: true);
                if (result.Success) await NotifyReturnedAsync(result.Withdrawal!, "chuyển không thành công");
            }
        }

        public Task<List<long>> GetProcessingIdsAsync(CancellationToken cancellationToken = default) =>
            _db.WalletWithdrawals.Where(w => w.Status == WithdrawalStatus.Processing).OrderBy(w => w.Id).Select(w => w.Id).ToListAsync(cancellationToken);

        // ===================== Đổi trạng thái =====================

        private async Task<WalletWithdrawal?> LockAsync(long id)
        {
            var w = (await _db.WalletWithdrawals
                    .FromSqlInterpolated($"SELECT * FROM WalletWithdrawals WITH (UPDLOCK, ROWLOCK) WHERE Id = {id}")
                    .ToListAsync())
                .SingleOrDefault();
            if (w != null) await _db.Entry(w).ReloadAsync(); // context có thể đang giữ bản đọc trước khi khóa
            return w;
        }

        /// <summary>
        /// Yêu cầu đang chuyển chỉ cổng chi mới kết thúc được, vì tiền có thể đã đi. Ngoại lệ: Chủ sân tắt cổng chi khi còn lệnh dở dang
        /// thì tự đối chiếu với ngân hàng rồi xử lý; người yêu cầu thì không bao giờ hủy được lệnh đang chuyển.
        /// </summary>
        private bool CanFinish(WithdrawalStatus current, bool byGateway, bool byRequester) => byGateway
            ? current == WithdrawalStatus.Processing
            : current == WithdrawalStatus.Pending || (current == WithdrawalStatus.Processing && !_payout.Enabled && !byRequester);

        private async Task<WithdrawalResult> FinishAsync(long id, WithdrawalStatus status, string? actorId, string? note, string? onlyUserId = null, bool byGateway = false)
        {
            note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            if (note?.Length > 300) note = note[..300];

            await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                var w = await LockAsync(id);
                if (w == null || (onlyUserId != null && w.UserId != onlyUserId)) return WithdrawalResult.Fail(NotFoundMessage);
                if (!CanFinish(w.Status, byGateway, byRequester: onlyUserId != null)) return NotOpen(w);

                if (status != WithdrawalStatus.Paid)
                {
                    var system = await _bank.GetSystemAccountAsync();
                    var account = await _bank.EnsureAccountAsync(w.UserId);
                    var back = await _bank.TransferAsync(system.Id, account.Id, w.Amount, BankTransactionType.WithdrawalReturn, null,
                        $"Trả lại tiền của yêu cầu rút #{w.Id}");
                    w.ReturnTransactionId = back.Id;
                }
                w.Status = status;
                w.Note = note;
                w.ProcessedAt = DateTime.UtcNow;
                w.ProcessedById = actorId;
                await _db.SaveChangesAsync();
                await tx.CommitAsync();
                return new WithdrawalResult(true, "", w);
            }
            catch (Exception ex) when (ex is BankException or DbUpdateException or SqlException)
            {
                _db.ChangeTracker.Clear();
                _logger.LogWarning(ex, "Không xử lý được yêu cầu rút tiền {Id}", id);
                return WithdrawalResult.Fail(ex is BankException ? ex.Message : BusyMessage);
            }
        }

        private const string BusyMessage = "Yêu cầu đang được xử lý ở nơi khác. Vui lòng thử lại.";
        private const string NotFoundMessage = "Không tìm thấy yêu cầu rút tiền.";

        private static WithdrawalResult NotOpen(WalletWithdrawal w) => WithdrawalResult.Fail(w.Status == WithdrawalStatus.Processing
            ? $"Yêu cầu #{w.Id} đang được chuyển khoản tự động, vui lòng chờ kết quả."
            : $"Yêu cầu #{w.Id} đã được xử lý trước đó.");

        // ===================== Thông báo và danh sách =====================

        private Task NotifyPaidAsync(WalletWithdrawal w) => NotifySafeAsync(() => _notifications.NotifyUserAsync(w.UserId,
            $"Đã chuyển khoản {Money.Vnd(w.Amount)}",
            $"Yêu cầu rút tiền #{w.Id} đã được chuyển về {w.BankName}, tài khoản ****{Tail(w.BankAccountNo)}." + (w.Note == null ? "" : $" {w.Note}"),
            "/Wallet", "bi-box-arrow-up", "green", sendEmail: true));

        private Task NotifyReturnedAsync(WalletWithdrawal w, string what) => NotifySafeAsync(() => _notifications.NotifyUserAsync(w.UserId,
            $"Yêu cầu rút {Money.Vnd(w.Amount)} {what}",
            $"Lý do: {w.Note}. Tiền đã về lại ví của bạn.", "/Wallet", "bi-x-circle", "red", sendEmail: true));

        private static string Tail(string accountNo) => accountNo.Length <= 4 ? accountNo : accountNo[^4..];

        private async Task NotifySafeAsync(Func<Task> send)
        {
            try { await send(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Không gửi được thông báo rút tiền"); }
        }

        public Task<List<WalletWithdrawal>> GetForUserAsync(string userId, int take) =>
            _db.WalletWithdrawals.AsNoTracking().Where(w => w.UserId == userId).OrderByDescending(w => w.Id).Take(take).ToListAsync();

        public Task<List<WalletWithdrawal>> GetOpenAsync() =>
            _db.WalletWithdrawals.AsNoTracking().Include(w => w.User)
                .Where(w => w.Status == WithdrawalStatus.Pending || w.Status == WithdrawalStatus.Processing).OrderBy(w => w.Id).ToListAsync();

        public Task<List<WalletWithdrawal>> GetProcessedAsync(int take) =>
            _db.WalletWithdrawals.AsNoTracking().Include(w => w.User)
                .Where(w => w.Status != WithdrawalStatus.Pending && w.Status != WithdrawalStatus.Processing)
                .OrderByDescending(w => w.ProcessedAt).Take(take).ToListAsync();
    }
}
