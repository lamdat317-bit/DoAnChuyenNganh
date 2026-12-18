using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    /// <summary>Kèo vừa bị đóng và những người cần được báo.</summary>
    public sealed record ClosedMatchPost(int PostId, string Title, DateOnly MatchDate, TimeSpan StartTime, List<string> PlayerIds);

    /// <summary>
    /// Đơn đặt sân bị hủy thì các kèo tạo từ đơn đó không còn sân để chơi: đóng kèo và báo cho người đã xin / đã được nhận.
    /// Dùng chung cho mọi đường hủy đơn (khách hủy, sân hủy, ghi nhận khách không đến, tự hủy khi quá hạn giữ chỗ).
    /// </summary>
    public static class LinkedMatchPosts
    {
        /// <summary>Đóng các kèo đang mở của đơn. Gọi trong transaction hủy đơn; gửi thông báo sau khi đã commit.</summary>
        public static async Task<List<ClosedMatchPost>> CloseAsync(ApplicationDbContext db, int bookingId)
        {
            var posts = await db.MatchPosts.AsNoTracking()
                .Where(p => p.BookingId == bookingId && (p.Status == MatchPostStatus.Open || p.Status == MatchPostStatus.Full))
                .Select(p => new
                {
                    p.Id, p.Title, p.MatchDate, p.StartTime,
                    Players = p.JoinRequests.Where(r => r.Status != JoinRequestStatus.Rejected).Select(r => r.UserId).ToList()
                })
                .ToListAsync();
            if (posts.Count == 0) return new List<ClosedMatchPost>();

            var ids = posts.Select(p => p.Id).ToList();
            await db.MatchPosts.Where(p => ids.Contains(p.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, MatchPostStatus.Cancelled));
            return posts.Select(p => new ClosedMatchPost(p.Id, p.Title, p.MatchDate, p.StartTime, p.Players.Distinct().ToList())).ToList();
        }

        public static async Task NotifyAsync(INotificationService notifications, IEnumerable<ClosedMatchPost> closed)
        {
            foreach (var p in closed)
            {
                foreach (var userId in p.PlayerIds)
                {
                    await notifications.NotifyUserAsync(userId, $"Kèo \"{p.Title}\" đã bị hủy",
                        $"Đơn đặt sân của kèo ngày {p.MatchDate:dd/MM} lúc {BookingRules.Hm(p.StartTime)} đã bị hủy nên trận không còn diễn ra.",
                        $"/Teamwork/Detail/{p.PostId}", "bi-calendar-x", "red", sendEmail: true);
                }
            }
        }
    }
}
