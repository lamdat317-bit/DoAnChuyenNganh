using System.Data;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    /// <summary>
    /// Hủy đơn + hoàn tiền tự động vào ví.
    /// - Khách tự hủy: chỉ trước giờ chơi. Đơn chưa thanh toán: hủy để nhả sân. Đơn đã thanh toán bằng ví:
    ///   hoàn theo <see cref="PaymentPolicy"/> (trong 10 phút sau khi trả tiền 100%; sau đó ≥12h 100%, 6h–12h 50%, &lt;6h 0%).
    /// - Chủ sân / Quản lý sân của cụm sân hủy đơn của khách: hoàn 100% (lỗi không phải ở khách). Tiền hoàn lấy từ ví Chủ sân;
    ///   ví thiếu tiền thì đơn vẫn hủy và chuyển "Chờ hoàn tiền" để Chủ sân nạp ví rồi hoàn.
    /// - Quản lý sân không hủy được đơn khách đã vào sân, hoặc đơn đã trả tiền và đã tới giờ chơi (chỉ Chủ sân);
    ///   Quản lý sân hủy đơn đã trả tiền thì Chủ sân được báo.
    /// - Nhân viên tự đặt sân để chơi: hủy đơn của mình theo đúng quy tắc khách hàng.
    /// - Đơn thuộc nhóm nhiều sân đang giữ dịch vụ của cả nhóm: dịch vụ chuyển sang đơn còn lại, chỉ hoàn phần tiền sân.
    /// - Đơn đã trả bằng hình thức cũ (chuyển khoản / tiền mặt, không có giao dịch ví): chuyển "Chờ hoàn tiền" để chủ sân hoàn tay như trước.
    /// </summary>
    public partial class PaymentService
    {
        private sealed record CancelContext(Booking Booking, string FacilityOwnerId, int FacilityId, string FacilityName,
            bool IsCustomer, bool IsStaff, bool IsOwner, string? ActorName, BankTransaction? WalletPayment);

        private async Task<CancelContext?> LoadCancelContextAsync(Booking? b, string userId)
        {
            if (b == null) return null;
            var facility = await _db.Courts.Where(c => c.Id == b.CourtId)
                .Select(c => new { c.FacilityId, c.Facility!.OwnerId, c.Facility.Name }).FirstAsync();
            // Chủ sân, hoặc Quản lý sân được giao cụm sân này
            bool isStaff = await FacilityAccess.CanOperateAsync(_db, userId, facility.FacilityId);
            bool isCustomer = b.CustomerId == userId && !b.IsCounterBooking;
            var actor = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Role, u.FullName }).FirstOrDefaultAsync();
            var payment = await _db.BankTransactions.AsNoTracking()
                .FirstOrDefaultAsync(t => t.BookingId == b.Id && t.Type == BankTransactionType.Payment);
            return new CancelContext(b, facility.OwnerId, facility.FacilityId, facility.Name, isCustomer, isStaff,
                actor?.Role == UserRole.Owner, actor?.FullName, payment);
        }

        /// <summary>Lý do không được hủy (null = được) và % hoàn tiền.</summary>
        private (string? Block, int Percent) EvaluateCancel(CancelContext ctx)
        {
            var b = ctx.Booking;
            if (!ctx.IsCustomer && !ctx.IsStaff) return ("Bạn không có quyền hủy đơn đặt sân này.", 0);
            if (b.Status == BookingStatus.Cancelled) return ($"Đơn #BK-{b.Id} đã được hủy trước đó.", 0);
            if (b.Status == BookingStatus.Completed) return ($"Đơn #BK-{b.Id} đã hoàn thành, không thể hủy.", 0);
            // Đơn của chính mình luôn theo quy tắc khách hàng, kể cả khi người đặt là nhân viên của cụm sân
            if (!ctx.IsCustomer) return (BookingRules.GetStaffCancelBlockReason(b, ctx.IsOwner, LocalNow), 100);

            if (b.CheckedInAt != null) return ("Vé đã được soát tại sân nên không thể tự hủy. Vui lòng liên hệ chủ sân.", 0);
            var hoursBefore = (BookingRules.StartsAt(b) - LocalNow).TotalHours;
            if (hoursBefore <= 0) return ("Đã đến hoặc quá giờ chơi nên không thể tự hủy đơn. Vui lòng liên hệ chủ sân.", 0);
            return (null, PaymentPolicy.RefundPercent(hoursBefore, BookingRules.MinutesSincePaid(b, UtcNow)));
        }

        /// <summary>
        /// Đặt nhiều sân 1 lần: dịch vụ đi kèm (thuê bóng, nước...) của cả nhóm nằm ở đơn đầu tiên.
        /// Hủy riêng đơn đó thì dịch vụ chuyển sang đơn còn lại này; null nếu không có đơn nào nhận được (dịch vụ hủy theo đơn).
        /// </summary>
        private Booking? FindServiceHeir(Booking cancelled, IEnumerable<Booking> group) =>
            group.FirstOrDefault(x => x.Id != cancelled.Id
                && x.Status == cancelled.Status
                && x.PaymentStatus == cancelled.PaymentStatus
                && x.CheckedInAt == null
                && BookingRules.StartsAt(x) > LocalNow
                && BookingRules.IsActiveNow(x, UtcNow));

        private Task<decimal> ServicesTotalAsync(int bookingId) =>
            _db.BookingServiceDetails.Where(d => d.BookingId == bookingId).SumAsync(d => d.SubTotal);

        /// <summary>Chuyển dịch vụ của nhóm sang đơn còn lại, trả về số tiền dịch vụ đã chuyển. Gọi trong transaction đã khóa cả nhóm.</summary>
        private async Task<decimal> MoveGroupServicesAsync(Booking cancelled, List<Booking> group)
        {
            var heir = FindServiceHeir(cancelled, group);
            if (heir == null) return 0;
            var services = await ServicesTotalAsync(cancelled.Id);
            if (services <= 0 || services >= cancelled.TotalAmount) return 0;

            await _db.BookingServiceDetails.Where(d => d.BookingId == cancelled.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.BookingId, heir.Id));
            await _db.Bookings.Where(x => x.Id == cancelled.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.TotalAmount, x => x.TotalAmount - services));
            await _db.Bookings.Where(x => x.Id == heir.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.TotalAmount, x => x.TotalAmount + services));
            return services;
        }

        public async Task<CancelPreview> PreviewCancelAsync(int bookingId, string userId)
        {
            var b = await _db.Bookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bookingId);
            var ctx = await LoadCancelContextAsync(b, userId);
            if (ctx == null) return new CancelPreview(false, "Đơn đặt sân không tồn tại.", false, 0, 0, 0);
            var (block, percent) = EvaluateCancel(ctx);
            bool isPaid = ctx.WalletPayment != null || b!.PaymentStatus is PaymentStatus.Paid or PaymentStatus.AwaitingVerification;
            long paid = 0, moved = 0;
            if (isPaid)
            {
                // Số tiền của riêng đơn này; dịch vụ của nhóm sẽ chuyển sang đơn còn lại nên không tính vào phần hoàn
                var total = b!.TotalAmount;
                if (!string.IsNullOrEmpty(b.GroupCode))
                {
                    var group = await _db.Bookings.AsNoTracking()
                        .Where(x => x.GroupCode == b.GroupCode && x.CustomerId == b.CustomerId).OrderBy(x => x.Id).ToListAsync();
                    if (FindServiceHeir(b, group) != null)
                    {
                        var services = await ServicesTotalAsync(b.Id);
                        if (services < total)
                        {
                            total -= services;
                            moved = Money.ToVnd(services);
                        }
                    }
                }
                paid = Money.ToVnd(total);
            }
            return new CancelPreview(block == null, block, paid > 0, percent, paid, PaymentPolicy.RefundAmount(paid, percent)) { MovedServices = moved };
        }

        public async Task<PaymentResult> CancelBookingAsync(int bookingId, string userId, string? reason)
        {
            reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            if (reason?.Length > 200) reason = reason[..200];

            CancelContext ctx;
            long refund;
            int percent;
            BankTransaction? refundTxn = null;
            decimal movedServices;
            List<ClosedMatchPost> closedPosts;

            await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                try
                {
                    // Khóa dòng booking: bấm "Hủy" 2 lần thì lần sau phải chờ, rồi thấy đơn đã hủy
                    var (b, group) = await LockOrderAsync(bookingId);
                    var loaded = await LoadCancelContextAsync(b, userId);
                    if (loaded == null) return PaymentResult.Fail("Đơn đặt sân không tồn tại.");
                    ctx = loaded;
                    var (block, p) = EvaluateCancel(ctx);
                    if (block != null) return PaymentResult.Fail(block);
                    percent = p;

                    var now = UtcNow;
                    var byText = ctx.IsCustomer ? "Khách hủy" : ctx.IsOwner ? "Chủ sân hủy" : "Quản lý sân hủy";
                    var note = reason == null ? null : $"{byText}: {reason}";

                    movedServices = await MoveGroupServicesAsync(b!, group);
                    var total = b!.TotalAmount - movedServices;

                    if (ctx.WalletPayment != null)
                    {
                        // Đã thanh toán bằng ví → hoàn tự động từ ví chủ sân về ví khách
                        refund = PaymentPolicy.RefundAmount(Money.ToVnd(total), percent);
                        if (refund > 0)
                        {
                            try
                            {
                                refundTxn = await _bank.TransferAsync(ctx.WalletPayment.ToAccountId, ctx.WalletPayment.FromAccountId!.Value,
                                    refund, BankTransactionType.Refund, bookingId,
                                    $"Hoàn {percent}% đơn #BK-{bookingId} ({byText.ToLower()})");
                            }
                            catch (InsufficientFundsException)
                            {
                                // Ví chủ sân thiếu tiền (báo trước khi đụng tới số dư): vẫn hủy đơn để nhả sân,
                                // khoản hoàn nằm ở trang Hoàn tiền tới khi Chủ sân nạp ví và bấm hoàn
                                refundTxn = null;
                            }
                        }
                        var refundNote = refund == 0
                            ? $"Hủy dưới {PaymentPolicy.PartialRefundHours} tiếng trước giờ chơi: không hoàn tiền"
                            : refundTxn != null
                                ? $"Đã hoàn {percent}% ({Money.Vnd(refund)}) vào ví · GD #{refundTxn.Id}"
                                : null;
                        var paymentStatus = refund == 0 ? PaymentStatus.Paid
                            : refundTxn != null ? PaymentStatus.Refunded : PaymentStatus.RefundPending;
                        await _db.Bookings.Where(x => x.Id == bookingId).ExecuteUpdateAsync(s => s
                            .SetProperty(x => x.Status, BookingStatus.Cancelled)
                            .SetProperty(x => x.CancelledAt, now)
                            .SetProperty(x => x.PaymentStatus, paymentStatus)
                            .SetProperty(x => x.RefundAmount, (decimal)refund)
                            .SetProperty(x => x.RefundedAt, refundTxn != null ? now : (DateTime?)null)
                            .SetProperty(x => x.RefundNote, refundNote)
                            .SetProperty(x => x.PaymentNote, x => note ?? x.PaymentNote));
                    }
                    else if (b.PaymentStatus is PaymentStatus.Paid or PaymentStatus.AwaitingVerification)
                    {
                        // Đơn trả bằng hình thức cũ (không qua ví): giữ luồng hoàn tay của chủ sân
                        refund = Money.ToVnd(BookingRules.RefundAmountFor(total, percent));
                        await _db.Bookings.Where(x => x.Id == bookingId).ExecuteUpdateAsync(s => s
                            .SetProperty(x => x.Status, BookingStatus.Cancelled)
                            .SetProperty(x => x.CancelledAt, now)
                            .SetProperty(x => x.PaymentStatus, x => refund > 0 ? PaymentStatus.RefundPending : x.PaymentStatus)
                            .SetProperty(x => x.RefundAmount, (decimal)refund)
                            .SetProperty(x => x.PaymentNote, x => note ?? x.PaymentNote));
                    }
                    else
                    {
                        // Chưa thanh toán: chỉ hủy để nhả sân
                        refund = 0;
                        await _db.Bookings.Where(x => x.Id == bookingId).ExecuteUpdateAsync(s => s
                            .SetProperty(x => x.Status, BookingStatus.Cancelled)
                            .SetProperty(x => x.CancelledAt, now)
                            .SetProperty(x => x.PaymentNote, x => note ?? x.PaymentNote));
                    }

                    // Kèo ghép đội tạo từ đơn này không còn sân để chơi
                    closedPosts = await LinkedMatchPosts.CloseAsync(_db, bookingId);

                    await BookingAudit.AddAsync(_db, bookingId, userId,
                        ctx.IsCustomer ? BookingLogAction.CancelledByCustomer : BookingLogAction.CancelledByStaff,
                        string.Join(" · ", new[]
                        {
                            reason,
                            refund == 0 ? null : refundTxn != null ? $"Hoàn {percent}% = {Money.Vnd(refund)} vào ví" : $"Chờ hoàn {Money.Vnd(refund)}",
                            movedServices > 0 ? $"Chuyển dịch vụ {Money.Vnd(Money.ToVnd(movedServices))} sang đơn cùng nhóm" : null
                        }.Where(x => x != null)));
                    await _db.SaveChangesAsync();

                    await tx.CommitAsync();
                }
                catch (BankException ex)
                {
                    return PaymentResult.Fail(ex.Message);
                }
                catch (Exception ex) when (IsDeadlock(ex))
                {
                    _logger.LogWarning(ex, "Xung đột khóa khi hủy đơn {BookingId}", bookingId);
                    return PaymentResult.Fail(BusyMessage);
                }
            }

            await NotifyCancelAsync(ctx, refund, percent, refundTxn);
            await NotifySafeAsync(() => LinkedMatchPosts.NotifyAsync(_notifications, closedPosts));

            string message = refundTxn != null
                ? $"Đã hủy đơn #BK-{bookingId}. Đã hoàn {Money.Vnd(refund)} ({percent}%) vào ví của khách."
                : refund > 0
                    ? ctx.WalletPayment != null
                        ? $"Đã hủy đơn #BK-{bookingId}. Ví chủ sân chưa đủ số dư nên khoản {Money.Vnd(refund)} đang chờ chủ sân nạp ví và hoàn lại."
                        : $"Đã hủy đơn #BK-{bookingId}. Khoản {Money.Vnd(refund)} đang chờ chủ sân hoàn lại."
                    : ctx.WalletPayment != null
                        ? $"Đã hủy đơn #BK-{bookingId}. Hủy dưới {PaymentPolicy.PartialRefundHours} tiếng trước giờ chơi nên không được hoàn tiền."
                        : $"Đã hủy đơn #BK-{bookingId}.";
            if (movedServices > 0)
                message += $" Dịch vụ đi kèm ({Money.Vnd(Money.ToVnd(movedServices))}) được chuyển sang sân còn lại trong nhóm.";
            return new PaymentResult(true, message) { RefundAmount = refund, TransactionId = refundTxn?.Id };
        }

        private async Task NotifyCancelAsync(CancelContext ctx, long refund, int percent, BankTransaction? refundTxn)
        {
            var b = ctx.Booking;
            var where = $"{ctx.FacilityName} · {b.BookingDate:dd/MM} {BookingRules.Hm(b.StartTime)}–{BookingRules.Hm(b.EndTime)}";
            var refundText = refund > 0
                ? refundTxn != null ? $" Đã hoàn {Money.Vnd(refund)} ({percent}%) vào ví." : $" Khoản {Money.Vnd(refund)} đang chờ chủ sân hoàn."
                : ctx.WalletPayment != null ? " Không hoàn tiền (hủy sát giờ)." : "";

            await NotifySafeAsync(async () =>
            {
                if (ctx.IsCustomer)
                {
                    await _notifications.NotifyFacilityOwnerAsync(ctx.FacilityId, $"Khách hủy đơn #BK-{b.Id}",
                        $"{b.CustomerName} đã hủy {where}.{refundText}",
                        $"/Owner/Facility/Bookings?facilityId={ctx.FacilityId}&q={b.Id}", "bi-calendar-x", refund > 0 ? "amber" : "red");
                }
                else if (!b.IsCounterBooking)
                {
                    await _notifications.NotifyUserAsync(b.CustomerId, $"Đơn #BK-{b.Id} đã bị chủ sân hủy",
                        $"{where}.{refundText}", $"/Booking/Confirmation?bookingId={b.Id}", "bi-calendar-x", "red", sendEmail: true);
                }

                // Tiền hoàn lấy từ ví Chủ sân: Quản lý sân hủy đơn đã trả tiền thì Chủ sân phải biết
                if (!ctx.IsCustomer && !ctx.IsOwner && refundTxn != null)
                {
                    await _notifications.NotifyUserAsync(ctx.FacilityOwnerId, $"Quản lý sân hủy đơn #BK-{b.Id} và hoàn {Money.Vnd(refund)}",
                        $"{ctx.ActorName} đã hủy đơn của {b.CustomerName} · {where}. Tiền hoàn được trừ từ ví của bạn (GD #{refundTxn.Id}).",
                        $"/Owner/Facility/Bookings?facilityId={ctx.FacilityId}&q={b.Id}", "bi-calendar-x", "amber");
                }

                // Ví Chủ sân thiếu tiền: nhắc Chủ sân nạp ví rồi hoàn, kể cả khi người bấm hủy là Quản lý sân
                if (refund > 0 && refundTxn == null)
                {
                    await _notifications.NotifyUserAsync(ctx.FacilityOwnerId, $"Cần hoàn {Money.Vnd(refund)} cho đơn #BK-{b.Id}",
                        $"{b.CustomerName} · {where}." + (ctx.WalletPayment != null ? " Ví của bạn chưa đủ số dư: hãy nạp thêm rồi bấm Hoàn tiền." : " Hãy chuyển trả khách rồi bấm Hoàn tiền."),
                        $"/Owner/Facility/Refunds?facilityId={ctx.FacilityId}", "bi-arrow-counterclockwise", "amber");
                }
            });
        }

        public async Task<PaymentResult> RefundToWalletAsync(int bookingId, string staffUserId, string? note)
        {
            note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            if (note?.Length > 200) note = note[..200];

            Booking booking;
            long amount;
            BankTransaction txn;
            CancelContext ctx;
            await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                try
                {
                    var (b, _) = await LockOrderAsync(bookingId);
                    var loaded = await LoadCancelContextAsync(b, staffUserId);
                    if (loaded == null) return PaymentResult.Fail("Đơn đặt sân không tồn tại.");
                    if (!loaded.IsStaff) return PaymentResult.Fail("Bạn không có quyền hoàn tiền đơn đặt sân này.");
                    if (loaded.WalletPayment == null) return PaymentResult.Fail($"Đơn #BK-{bookingId} không thanh toán bằng ví.");
                    if (b!.PaymentStatus != PaymentStatus.RefundPending)
                        return PaymentResult.Fail($"Đơn #BK-{bookingId} không có yêu cầu hoàn tiền đang chờ.");
                    ctx = loaded;
                    booking = b;
                    amount = Money.ToVnd(b.RefundAmount ?? b.TotalAmount);

                    txn = await _bank.TransferAsync(ctx.WalletPayment.ToAccountId, ctx.WalletPayment.FromAccountId!.Value,
                        amount, BankTransactionType.Refund, bookingId, $"Hoàn tiền đơn #BK-{bookingId}");
                    var now = UtcNow;
                    var refundNote = $"Đã hoàn {Money.Vnd(amount)} vào ví · GD #{txn.Id}" + (note == null ? "" : $" · {note}");
                    await _db.Bookings.Where(x => x.Id == bookingId).ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.PaymentStatus, PaymentStatus.Refunded)
                        .SetProperty(x => x.RefundedAt, now)
                        .SetProperty(x => x.RefundNote, refundNote));
                    await BookingAudit.AddAsync(_db, bookingId, staffUserId, BookingLogAction.Refunded, refundNote);
                    await _db.SaveChangesAsync();
                    await tx.CommitAsync();
                }
                catch (InsufficientFundsException ex)
                {
                    return new PaymentResult(false, $"Ví nhận tiền của cụm sân chỉ còn {Money.Vnd(ex.Balance)}, cần {Money.Vnd(ex.Required)} để hoàn. Vui lòng nạp thêm {Money.Vnd(ex.Required - ex.Balance)}.")
                    {
                        InsufficientFunds = true,
                        Shortfall = ex.Required - ex.Balance
                    };
                }
                catch (BankException ex)
                {
                    return PaymentResult.Fail(ex.Message);
                }
                catch (Exception ex) when (IsDeadlock(ex))
                {
                    _logger.LogWarning(ex, "Xung đột khóa khi hoàn tiền đơn {BookingId}", bookingId);
                    return PaymentResult.Fail(BusyMessage);
                }
            }

            await NotifySafeAsync(() => _notifications.NotifyUserAsync(booking.CustomerId, $"Đã hoàn {Money.Vnd(amount)} cho đơn #BK-{bookingId}",
                $"{ctx.FacilityName}: tiền đã vào ví của bạn (GD #{txn.Id}).",
                $"/Booking/Confirmation?bookingId={bookingId}", "bi-cash-stack", "green", sendEmail: true));
            return new PaymentResult(true, $"Đã hoàn {Money.Vnd(amount)} vào ví khách cho đơn #BK-{bookingId}.") { RefundAmount = amount, TransactionId = txn.Id };
        }
    }
}
