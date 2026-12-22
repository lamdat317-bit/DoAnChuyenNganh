using System.Data;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    /// <summary>Hoàn tiền theo khiếu nại cho đơn đã chơi xong (chỉ Chủ sân, một lần cho mỗi đơn, phải có lý do).</summary>
    public partial class PaymentService
    {
        public const int ComplaintReasonMinLength = 5;

        public async Task<PaymentResult> RefundComplaintAsync(int bookingId, string ownerUserId, long amount, string? reason)
        {
            reason = reason?.Trim() ?? "";
            if (reason.Length < ComplaintReasonMinLength) return PaymentResult.Fail($"Vui lòng ghi lý do hoàn tiền (ít nhất {ComplaintReasonMinLength} ký tự).");
            if (reason.Length > 200) reason = reason[..200];

            CancelContext ctx;
            BankTransaction? txn = null;
            await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                try
                {
                    var (b, _) = await LockOrderAsync(bookingId);
                    var loaded = await LoadCancelContextAsync(b, ownerUserId);
                    if (loaded == null) return PaymentResult.Fail("Đơn đặt sân không tồn tại.");
                    ctx = loaded;
                    if (!ctx.IsOwner || !ctx.IsStaff) return PaymentResult.Fail("Chỉ Chủ sân được hoàn tiền theo khiếu nại.");
                    if (BookingRules.GetComplaintRefundBlockReason(b!, LocalNow) is { } block) return PaymentResult.Fail(block);
                    var paid = Money.ToVnd(b!.TotalAmount);
                    if (amount <= 0 || amount > paid) return PaymentResult.Fail($"Số tiền hoàn phải lớn hơn 0 và không quá {Money.Vnd(paid)} khách đã trả.");

                    if (ctx.WalletPayment != null)
                    {
                        txn = await _bank.TransferAsync(ctx.WalletPayment.ToAccountId, ctx.WalletPayment.FromAccountId!.Value,
                            amount, BankTransactionType.Refund, bookingId, $"Hoàn theo khiếu nại đơn #BK-{bookingId}");
                    }

                    var now = UtcNow;
                    var note = (txn != null ? $"Đã hoàn {Money.Vnd(amount)} vào ví · GD #{txn.Id}" : $"Đã trả tay {Money.Vnd(amount)}") + $" · Khiếu nại: {reason}";
                    await _db.Bookings.Where(x => x.Id == bookingId).ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.PaymentStatus, PaymentStatus.Refunded)
                        .SetProperty(x => x.RefundAmount, (decimal)amount)
                        .SetProperty(x => x.RefundedAt, now)
                        .SetProperty(x => x.RefundNote, note));
                    await BookingAudit.AddAsync(_db, bookingId, ownerUserId, BookingLogAction.ComplaintRefunded, note);
                    await _db.SaveChangesAsync();
                    await tx.CommitAsync();
                }
                catch (InsufficientFundsException ex)
                {
                    return new PaymentResult(false, $"Ví của bạn chỉ còn {Money.Vnd(ex.Balance)}, cần {Money.Vnd(ex.Required)} để hoàn. Vui lòng nạp thêm {Money.Vnd(ex.Required - ex.Balance)}.")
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
                    _logger.LogWarning(ex, "Xung đột khóa khi hoàn tiền khiếu nại đơn {BookingId}", bookingId);
                    return PaymentResult.Fail(BusyMessage);
                }
            }

            if (!ctx.Booking.IsCounterBooking)
            {
                await NotifySafeAsync(() => _notifications.NotifyUserAsync(ctx.Booking.CustomerId, $"Hoàn {Money.Vnd(amount)} cho đơn #BK-{bookingId}",
                    $"{ctx.FacilityName}: {reason}. " + (txn != null ? $"Tiền đã vào ví của bạn (GD #{txn.Id})." : "Chủ sân ghi nhận đã trả tiền trực tiếp cho bạn."),
                    $"/Booking/Confirmation?bookingId={bookingId}", "bi-cash-stack", "green", sendEmail: true));
            }
            return new PaymentResult(true, txn != null
                ? $"Đã hoàn {Money.Vnd(amount)} vào ví khách cho đơn #BK-{bookingId}."
                : $"Đã ghi nhận trả {Money.Vnd(amount)} cho khách đơn #BK-{bookingId}. Đơn không trả bằng ví nên bạn cần tự đưa tiền cho khách.")
            { RefundAmount = amount, TransactionId = txn?.Id };
        }
    }
}
