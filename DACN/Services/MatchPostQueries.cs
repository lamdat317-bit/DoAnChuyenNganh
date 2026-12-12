using System;
using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    public static class MatchPostQueries
    {
        /// <summary>
        /// Chỉ giữ các kèo chưa tới giờ bắt đầu (ngày sau hôm nay, hoặc hôm nay nhưng giờ bắt đầu còn ở phía trước).
        /// Kèo đã qua giờ sẽ tự biến mất khỏi danh sách mà không cần xóa; dữ liệu vẫn còn trong "Kèo của tôi".
        /// </summary>
        public static IQueryable<MatchPost> NotStarted(this IQueryable<MatchPost> query)
        {
            var now = DateTime.Now;
            var today = DateOnly.FromDateTime(now);
            var nowTime = now.TimeOfDay;
            return query.Where(p => p.MatchDate > today || (p.MatchDate == today && p.StartTime > nowTime));
        }

        /// <summary>
        /// Kèo khác trùng giờ mà người này đã chắc chắn tham gia: đã được nhận vào, hoặc (nếu <paramref name="includeOwnPosts"/>)
        /// là đội trưởng. Trả về mô tả ngắn để báo lỗi, null nếu không trùng. Yêu cầu còn đang chờ duyệt không tính.
        /// </summary>
        public static async Task<string?> FindOverlapAsync(ApplicationDbContext db, string userId, DateOnly date, TimeSpan start, TimeSpan end,
            int excludePostId, bool includeOwnPosts)
        {
            var overlap = await db.MatchPosts.AsNoTracking()
                .Where(p => p.Id != excludePostId
                    && p.MatchDate == date && p.StartTime < end && p.EndTime > start
                    && p.Status != MatchPostStatus.Cancelled
                    && (p.Booking == null || p.Booking.Status != BookingStatus.Cancelled)
                    && (p.JoinRequests.Any(r => r.UserId == userId && r.Status == JoinRequestStatus.Accepted)
                        || (includeOwnPosts && p.CreatorId == userId)))
                .OrderBy(p => p.StartTime)
                .Select(p => new { p.Title, p.StartTime, p.EndTime })
                .FirstOrDefaultAsync();
            return overlap == null ? null
                : $"\"{overlap.Title}\" ({BookingRules.Hm(overlap.StartTime)}–{BookingRules.Hm(overlap.EndTime)} cùng ngày)";
        }
    }
}
