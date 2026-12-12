using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    /// <summary>
    /// Ghi lịch sử thao tác trên đơn đặt sân. Hàm chỉ thêm dòng vào DbContext, nơi gọi tự SaveChanges
    /// để lịch sử được lưu cùng lúc với thay đổi của đơn (đơn lưu lỗi thì lịch sử cũng không được ghi).
    /// </summary>
    public static class BookingAudit
    {
        public const string SystemName = "Hệ thống";

        public static async Task AddAsync(ApplicationDbContext db, int bookingId, string? actorId, BookingLogAction action, string? note = null)
        {
            string? name = null;
            if (!string.IsNullOrEmpty(actorId))
                name = await db.Users.AsNoTracking().Where(u => u.Id == actorId).Select(u => u.FullName).FirstOrDefaultAsync();

            db.BookingLogs.Add(new BookingLog
            {
                BookingId = bookingId,
                Action = action,
                ActorId = string.IsNullOrEmpty(actorId) ? null : actorId,
                ActorName = Cut(string.IsNullOrWhiteSpace(name) ? SystemName : name, 100),
                Note = string.IsNullOrWhiteSpace(note) ? null : Cut(note.Trim(), 500),
                CreatedAt = System.DateTime.UtcNow
            });
        }

        /// <summary>
        /// Trong các đơn đã hủy, đơn nào do chính khách hủy. Xét lần hủy gần nhất trong lịch sử;
        /// đơn hủy trước khi có lịch sử thì dựa vào ghi chú "Khách hủy".
        /// </summary>
        public static async Task<HashSet<int>> CancelledByCustomerAsync(ApplicationDbContext db, IEnumerable<Booking> bookings)
        {
            var cancelled = bookings.Where(b => b.Status == BookingStatus.Cancelled).ToList();
            if (cancelled.Count == 0) return new HashSet<int>();

            var ids = cancelled.Select(b => b.Id).ToList();
            var logs = await db.BookingLogs.AsNoTracking()
                .Where(l => ids.Contains(l.BookingId)
                            && (l.Action == BookingLogAction.CancelledByCustomer || l.Action == BookingLogAction.CancelledByStaff
                                || l.Action == BookingLogAction.TransferRejected || l.Action == BookingLogAction.NoShow))
                .Select(l => new { l.Id, l.BookingId, l.Action })
                .ToListAsync();
            var last = logs.GroupBy(l => l.BookingId).ToDictionary(g => g.Key, g => g.OrderByDescending(l => l.Id).First().Action);

            return cancelled
                .Where(b => last.TryGetValue(b.Id, out var action)
                    ? action == BookingLogAction.CancelledByCustomer
                    : b.PaymentNote?.StartsWith("Khách hủy") == true)
                .Select(b => b.Id)
                .ToHashSet();
        }

        public static string Label(BookingLogAction action) => action switch
        {
            BookingLogAction.CounterCreated => "Tạo đơn tại quầy",
            BookingLogAction.Confirmed => "Xác nhận đơn",
            BookingLogAction.CashCollected => "Thu tiền tại quầy",
            BookingLogAction.TransferVerified => "Xác nhận chuyển khoản",
            BookingLogAction.TransferRejected => "Từ chối biên lai",
            BookingLogAction.Completed => "Đánh dấu hoàn thành",
            BookingLogAction.CheckedIn => "Soát vé",
            BookingLogAction.NoShow => "Ghi nhận khách không đến",
            BookingLogAction.CourtTransferred => "Chuyển sân",
            BookingLogAction.CancelledByCustomer => "Khách hủy đơn",
            BookingLogAction.CancelledByStaff => "Chủ sân hủy đơn",
            BookingLogAction.Refunded => "Hoàn tiền",
            BookingLogAction.Reopened => "Mở lại đơn",
            BookingLogAction.NoShowUndone => "Bỏ ghi nhận không đến",
            _ => action.ToString()
        };

        private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;
    }
}
