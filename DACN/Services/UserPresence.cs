using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace DACN.Services
{
    /// <summary>
    /// Trạng thái "đang hoạt động" của tài khoản: dựa vào lần cuối tài khoản truy cập web.
    /// Trang đang mở (và đang xem) gửi tín hiệu mỗi phút, nên tắt tab / ẩn tab / đăng xuất thì sau vài phút thành ngoại tuyến.
    /// </summary>
    public static class UserPresence
    {
        /// <summary>Truy cập trong ngần này phút gần nhất thì tính là đang hoạt động.</summary>
        public const int OnlineMinutes = 5;

        /// <summary>Mỗi tài khoản ghi thời điểm truy cập vào database tối đa 1 lần trong khoảng này (đỡ ghi mỗi request).</summary>
        public static readonly TimeSpan WriteInterval = TimeSpan.FromMinutes(1);

        public static DateTime OnlineSinceUtc(DateTime nowUtc) => nowUtc.AddMinutes(-OnlineMinutes);

        public static bool IsOnline(DateTime? lastSeenUtc, DateTime? signedOutUtc, DateTime nowUtc) =>
            lastSeenUtc is { } seen
            && seen > OnlineSinceUtc(nowUtc)
            && (signedOutUtc is not { } signedOut || seen > signedOut);

        public static bool IsOnline(ApplicationUser u, DateTime nowUtc) => IsOnline(u.LastSeenAt, u.LastSignedOutAt, nowUtc);

        /// <summary>"vừa xong", "5 phút trước", "3 giờ trước", "2 ngày trước", hoặc ngày cụ thể nếu đã lâu.</summary>
        public static string LastSeenText(DateTime? lastSeenUtc, DateTime nowUtc)
        {
            if (lastSeenUtc is not { } seen) return "Chưa đăng nhập";
            var ago = nowUtc - seen;
            if (ago < TimeSpan.FromMinutes(1)) return "Truy cập vừa xong";
            if (ago < TimeSpan.FromHours(1)) return $"Truy cập {(int)ago.TotalMinutes} phút trước";
            if (ago < TimeSpan.FromDays(1)) return $"Truy cập {(int)ago.TotalHours} giờ trước";
            if (ago < TimeSpan.FromDays(30)) return $"Truy cập {(int)ago.TotalDays} ngày trước";
            return $"Truy cập {DateTime.SpecifyKind(seen, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy}";
        }

        public static string CacheKey(string userId) => "presence:" + userId;

        /// <summary>Đăng xuất: không còn tính là đang hoạt động (thiết bị khác còn đăng nhập thì truy cập kế tiếp sẽ bật lại).</summary>
        public static async Task MarkSignedOutAsync(ApplicationDbContext db, IMemoryCache cache, string userId)
        {
            var now = DateTime.UtcNow;
            cache.Remove(CacheKey(userId));
            await db.Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastSeenAt, now).SetProperty(u => u.LastSignedOutAt, now));
        }
    }

    /// <summary>Ghi lại lần truy cập gần nhất của tài khoản đang đăng nhập (tối đa 1 lần/phút mỗi tài khoản).</summary>
    public sealed class LastSeenMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<LastSeenMiddleware> _logger;

        public LastSeenMiddleware(RequestDelegate next, ILogger<LastSeenMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context, IMemoryCache cache, ApplicationDbContext db)
        {
            var userId = context.User.Identity?.IsAuthenticated == true
                ? context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                : null;

            if (!string.IsNullOrEmpty(userId) && !cache.TryGetValue(UserPresence.CacheKey(userId), out _))
            {
                cache.Set(UserPresence.CacheKey(userId), true, UserPresence.WriteInterval);
                try
                {
                    var now = DateTime.UtcNow;
                    await db.Users.Where(u => u.Id == userId)
                        .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastSeenAt, now));
                }
                catch (Exception ex)
                {
                    // Không ghi được thời điểm truy cập thì bỏ qua, không làm hỏng trang người dùng đang mở
                    _logger.LogWarning(ex, "Không ghi được lần truy cập của tài khoản {UserId}", userId);
                }
            }

            await _next(context);
        }
    }
}
