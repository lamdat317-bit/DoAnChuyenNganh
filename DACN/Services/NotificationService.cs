using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DACN.Services
{
    public interface INotificationService
    {
        /// <summary>Tạo thông báo trong ứng dụng cho 1 người dùng (tùy chọn gửi kèm email).</summary>
        Task NotifyUserAsync(string userId, string title, string? message, string? url,
            string icon = "bi-bell", string tone = "green", bool sendEmail = false);

        /// <summary>Thông báo trong ứng dụng cho chủ cụm sân và các Quản lý sân được giao cụm sân đó.</summary>
        Task NotifyFacilityOwnerAsync(int facilityId, string title, string? message, string? url,
            string icon = "bi-bell", string tone = "green");

        /// <summary>Gửi thông báo cho tất cả tài khoản Chủ sân (cấp cao nhất).</summary>
        Task NotifyOwnersAsync(string title, string? message, string? url, string icon = "bi-bell", string tone = "blue");

        Task<int> CountUnreadAsync(string userId);
        Task<List<Notification>> GetLatestAsync(string userId, int take);
        Task MarkAllReadAsync(string userId);
    }

    public class NotificationService : INotificationService
    {
        private readonly ApplicationDbContext _context;
        private readonly EmailQueue _emails;
        private readonly ILogger<NotificationService> _logger;

        public NotificationService(ApplicationDbContext context, EmailQueue emails, ILogger<NotificationService> logger)
        {
            _context = context;
            _emails = emails;
            _logger = logger;
        }

        public async Task NotifyUserAsync(string userId, string title, string? message, string? url,
            string icon = "bi-bell", string tone = "green", bool sendEmail = false)
        {
            if (string.IsNullOrEmpty(userId)) return;
            try
            {
                _context.Notifications.Add(new Notification
                {
                    UserId = userId,
                    Title = Cut(title, 150),
                    Message = message == null ? null : Cut(message, 1000),
                    Url = url,
                    Icon = icon,
                    Tone = tone
                });
                await _context.SaveChangesAsync();

                if (sendEmail)
                {
                    var email = await _context.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync();
                    if (!string.IsNullOrEmpty(email))
                    {
                        _emails.Enqueue(email, title, EmailTemplate(title, message, url)); // gửi ở job nền, không bắt người dùng chờ
                    }
                }
            }
            catch (Exception ex)
            {
                // Thông báo lỗi không được làm hỏng nghiệp vụ chính (đặt sân, thanh toán...)
                _logger.LogWarning(ex, "Không tạo được thông báo cho {UserId}", userId);
            }
        }

        public async Task NotifyFacilityOwnerAsync(int facilityId, string title, string? message, string? url,
            string icon = "bi-bell", string tone = "green")
        {
            var ownerId = await _context.Facilities.AsNoTracking()
                .Where(f => f.Id == facilityId)
                .Select(f => f.OwnerId)
                .FirstOrDefaultAsync();
            if (ownerId == null) return;

            await NotifyUserAsync(ownerId, title, message, url, icon, tone);

            // Các Quản lý sân được giao cụm sân này cũng nhận thông báo vận hành
            var managerIds = await _context.FacilityStaffs.AsNoTracking()
                .Where(s => s.FacilityId == facilityId && s.UserId != ownerId)
                .Select(s => s.UserId)
                .ToListAsync();
            foreach (var id in managerIds)
            {
                await NotifyUserAsync(id, title, message, url, icon, tone);
            }
        }

        public async Task NotifyOwnersAsync(string title, string? message, string? url, string icon = "bi-bell", string tone = "blue")
        {
            var ownerIds = await _context.Users.Where(u => u.Role == UserRole.Owner).Select(u => u.Id).ToListAsync();
            foreach (var id in ownerIds)
            {
                await NotifyUserAsync(id, title, message, url, icon, tone);
            }
        }

        public Task<int> CountUnreadAsync(string userId)
            => _context.Notifications.CountAsync(n => n.UserId == userId && !n.IsRead);

        public Task<List<Notification>> GetLatestAsync(string userId, int take)
            => _context.Notifications.AsNoTracking()
                .Where(n => n.UserId == userId)
                .OrderByDescending(n => n.CreatedAt)
                .Take(take)
                .ToListAsync();

        public Task MarkAllReadAsync(string userId)
            => _context.Notifications.Where(n => n.UserId == userId && !n.IsRead)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true));

        private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

        private static string EmailTemplate(string title, string? message, string? url)
        {
            static string enc(string s) => System.Net.WebUtility.HtmlEncode(s);
            return $@"<div style=""font-family:Segoe UI,Arial,sans-serif;max-width:520px;margin:auto;border:1px solid #e5e9f0;border-radius:12px;overflow:hidden"">
<div style=""background:#16a34a;color:#fff;padding:16px 20px;font-weight:700;font-size:18px"">DatSan247</div>
<div style=""padding:20px;color:#0f172a""><h2 style=""font-size:18px;margin:0 0 8px"">{enc(title)}</h2>
<p style=""color:#475569;line-height:1.6"">{enc(message ?? "")}</p>
{(string.IsNullOrEmpty(url) ? "" : $@"<p style=""color:#64748b;font-size:13px"">Đăng nhập DatSan247 để xem chi tiết.</p>")}
</div></div>";
        }
    }
}
