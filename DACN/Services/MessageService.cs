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
    /// <summary>Một người trong danh bạ tin nhắn (bên trái trang Tin nhắn).</summary>
    public class ChatContact
    {
        public string Id { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public UserRole Role { get; set; }
        public bool IsLocked { get; set; }

        /// <summary>Quản lý sân: các cụm sân được giao. Chủ sân: các cụm sân sở hữu mà mình đang được giao.</summary>
        public List<string> Facilities { get; set; } = new();

        public string? LastMessage { get; set; }
        public DateTime? LastAt { get; set; }
        public bool LastFromMe { get; set; }
        public int Unread { get; set; }

        public string Initials => string.Concat((string.IsNullOrWhiteSpace(FullName) ? "?" : FullName)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).TakeLast(2).Select(w => char.ToUpper(w[0])));
    }

    public record SendMessageResult(bool IsSuccess, string? Error, DirectMessage? Message)
    {
        public static SendMessageResult Fail(string error) => new(false, error, null);
        public static SendMessageResult Ok(DirectMessage m) => new(true, null, m);
    }

    /// <summary>
    /// Nhắn tin nội bộ: Chủ sân nhắn được cho mọi Quản lý sân, Quản lý sân nhắn được cho Chủ sân.
    /// Khách hàng không có chức năng này; Quản lý sân không nhắn cho nhau.
    /// </summary>
    public interface IMessageService
    {
        /// <summary>Vai trò được nhắn tin với người có vai trò <paramref name="role"/> (null = không được nhắn).</summary>
        UserRole? PartnerRole(UserRole? role);

        Task<List<ChatContact>> GetContactsAsync(string userId);
        Task<ChatContact?> GetContactAsync(string userId, string otherId);

        /// <summary>Tin nhắn giữa 2 người, cũ → mới. <paramref name="afterId"/> &gt; 0 thì chỉ lấy tin mới hơn.</summary>
        Task<List<DirectMessage>> GetThreadAsync(string userId, string otherId, int afterId = 0, int take = 200);

        /// <summary>Đánh dấu đã đọc mọi tin <paramref name="otherId"/> gửi cho mình.</summary>
        Task MarkThreadReadAsync(string userId, string otherId);

        /// <summary>Id tin mới nhất mình gửi mà người kia đã đọc (để hiện "Đã xem").</summary>
        Task<int> LastSeenIdAsync(string userId, string otherId);

        Task<SendMessageResult> SendAsync(string senderId, string recipientId, string? content);
        Task<int> CountUnreadAsync(string userId);
    }

    public class MessageService : IMessageService
    {
        private readonly ApplicationDbContext _db;
        private readonly INotificationService _notifications;
        private readonly ILogger<MessageService> _logger;

        public MessageService(ApplicationDbContext db, INotificationService notifications, ILogger<MessageService> logger)
        {
            _db = db;
            _notifications = notifications;
            _logger = logger;
        }

        public UserRole? PartnerRole(UserRole? role) => PartnerOf(role);

        /// <summary>Chủ sân ↔ Quản lý sân; Khách hàng không nhắn tin nội bộ.</summary>
        public static UserRole? PartnerOf(UserRole? role) => role switch
        {
            UserRole.Owner => UserRole.FacilityManager,
            UserRole.FacilityManager => UserRole.Owner,
            _ => null
        };

        private async Task<UserRole?> PartnerRoleOfAsync(string userId)
            => PartnerRole(await FacilityAccess.RoleOfAsync(_db, userId));

        public async Task<List<ChatContact>> GetContactsAsync(string userId)
        {
            var partner = await PartnerRoleOfAsync(userId);
            if (partner == null) return new();
            return await LoadContactsAsync(userId, partner.Value, null);
        }

        public async Task<ChatContact?> GetContactAsync(string userId, string otherId)
        {
            if (string.IsNullOrEmpty(otherId) || otherId == userId) return null;
            var partner = await PartnerRoleOfAsync(userId);
            if (partner == null) return null;
            return (await LoadContactsAsync(userId, partner.Value, otherId)).FirstOrDefault();
        }

        private async Task<List<ChatContact>> LoadContactsAsync(string userId, UserRole partner, string? onlyId)
        {
            var now = DateTimeOffset.UtcNow;
            var users = await _db.Users.AsNoTracking()
                .Where(u => u.Role == partner && u.Id != userId && (onlyId == null || u.Id == onlyId))
                .Select(u => new ChatContact
                {
                    Id = u.Id,
                    FullName = u.FullName,
                    Email = u.Email,
                    Phone = u.PhoneNumber,
                    Role = u.Role,
                    IsLocked = u.LockoutEnd != null && u.LockoutEnd > now
                })
                .ToListAsync();
            if (users.Count == 0) return users;
            var ids = users.Select(u => u.Id).ToList();

            if (partner == UserRole.FacilityManager)
            {
                // Chủ sân xem: mỗi quản lý đang phụ trách cụm sân nào
                var staff = await _db.FacilityStaffs.AsNoTracking()
                    .Where(s => ids.Contains(s.UserId))
                    .Select(s => new { s.UserId, s.Facility!.Name })
                    .ToListAsync();
                foreach (var u in users)
                    u.Facilities = staff.Where(s => s.UserId == u.Id).Select(s => s.Name).OrderBy(n => n).ToList();
            }
            else
            {
                // Quản lý sân xem: Chủ sân nào sở hữu các cụm sân mình đang phụ trách
                var owned = await _db.FacilityStaffs.AsNoTracking()
                    .Where(s => s.UserId == userId && ids.Contains(s.Facility!.OwnerId))
                    .Select(s => new { s.Facility!.OwnerId, s.Facility.Name })
                    .ToListAsync();
                foreach (var u in users)
                    u.Facilities = owned.Where(o => o.OwnerId == u.Id).Select(o => o.Name).OrderBy(n => n).ToList();
            }

            // Tin cuối cùng của từng cuộc trò chuyện
            var lastIds = await _db.DirectMessages.AsNoTracking()
                .Where(m => (m.SenderId == userId && ids.Contains(m.RecipientId)) || (m.RecipientId == userId && ids.Contains(m.SenderId)))
                .GroupBy(m => m.SenderId == userId ? m.RecipientId : m.SenderId)
                .Select(g => g.Max(m => m.Id))
                .ToListAsync();
            var last = await _db.DirectMessages.AsNoTracking()
                .Where(m => lastIds.Contains(m.Id))
                .ToListAsync();
            var unread = await _db.DirectMessages.AsNoTracking()
                .Where(m => m.RecipientId == userId && m.ReadAt == null && ids.Contains(m.SenderId))
                .GroupBy(m => m.SenderId)
                .Select(g => new { SenderId = g.Key, Count = g.Count() })
                .ToListAsync();

            foreach (var u in users)
            {
                var m = last.FirstOrDefault(x => x.SenderId == u.Id || x.RecipientId == u.Id);
                if (m != null)
                {
                    u.LastMessage = m.Content.Length > 80 ? m.Content[..80] + "…" : m.Content;
                    u.LastAt = m.CreatedAt;
                    u.LastFromMe = m.SenderId == userId;
                }
                u.Unread = unread.FirstOrDefault(x => x.SenderId == u.Id)?.Count ?? 0;
            }

            // Cuộc trò chuyện mới nhất lên đầu; chưa nhắn lần nào: người liên quan tới cụm sân của mình trước, rồi theo tên
            return users
                .OrderByDescending(u => u.LastAt ?? DateTime.MinValue)
                .ThenByDescending(u => u.Facilities.Count > 0)
                .ThenBy(u => u.FullName)
                .ToList();
        }

        public Task<List<DirectMessage>> GetThreadAsync(string userId, string otherId, int afterId = 0, int take = 200)
            => _db.DirectMessages.AsNoTracking()
                .Where(m => m.Id > afterId &&
                            ((m.SenderId == userId && m.RecipientId == otherId) || (m.SenderId == otherId && m.RecipientId == userId)))
                .OrderByDescending(m => m.Id)
                .Take(take)
                .OrderBy(m => m.Id)
                .ToListAsync();

        public Task MarkThreadReadAsync(string userId, string otherId)
            => _db.DirectMessages
                .Where(m => m.SenderId == otherId && m.RecipientId == userId && m.ReadAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.ReadAt, DateTime.UtcNow));

        public async Task<int> LastSeenIdAsync(string userId, string otherId)
            => await _db.DirectMessages.AsNoTracking()
                .Where(m => m.SenderId == userId && m.RecipientId == otherId && m.ReadAt != null)
                .MaxAsync(m => (int?)m.Id) ?? 0;

        public async Task<SendMessageResult> SendAsync(string senderId, string recipientId, string? content)
        {
            var text = (content ?? string.Empty).Replace("\r\n", "\n").Trim();
            if (text.Length == 0) return SendMessageResult.Fail("Tin nhắn đang trống.");
            if (text.Length > DirectMessage.MaxLength)
                return SendMessageResult.Fail($"Tin nhắn dài tối đa {DirectMessage.MaxLength:N0} ký tự.");

            var sender = await _db.Users.AsNoTracking()
                .Where(u => u.Id == senderId)
                .Select(u => new { u.FullName, u.Role })
                .FirstOrDefaultAsync();
            var partner = PartnerRole(sender?.Role);
            if (sender == null || partner == null)
                return SendMessageResult.Fail("Chỉ Chủ sân và Quản lý sân mới dùng được tin nhắn nội bộ.");

            var recipientOk = await _db.Users.AnyAsync(u => u.Id == recipientId && u.Id != senderId && u.Role == partner);
            if (!recipientOk)
            {
                return SendMessageResult.Fail(sender.Role == UserRole.Owner
                    ? "Chỉ nhắn được cho tài khoản Quản lý sân."
                    : "Chỉ nhắn được cho tài khoản Chủ sân.");
            }

            // Báo lên chuông thông báo khi đây là tin chưa đọc đầu tiên (tránh mỗi tin một thông báo)
            var firstUnread = !await _db.DirectMessages.AnyAsync(m => m.SenderId == senderId && m.RecipientId == recipientId && m.ReadAt == null);

            var message = new DirectMessage
            {
                SenderId = senderId,
                RecipientId = recipientId,
                Content = text,
                CreatedAt = DateTime.UtcNow
            };
            _db.DirectMessages.Add(message);
            await _db.SaveChangesAsync();

            if (firstUnread)
            {
                try
                {
                    var preview = text.Length > 120 ? text[..120] + "…" : text;
                    await _notifications.NotifyUserAsync(recipientId,
                        $"Tin nhắn mới từ {sender.FullName}",
                        preview,
                        $"/Owner/Messages?with={Uri.EscapeDataString(senderId)}",
                        "bi-chat-dots", "blue");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Không tạo được thông báo tin nhắn {MessageId}", message.Id);
                }
            }

            return SendMessageResult.Ok(message);
        }

        /// <summary>Số tin chưa đọc (chỉ tính người còn hiện trong danh bạ, vd bỏ qua tài khoản đã bị đổi vai trò).</summary>
        public async Task<int> CountUnreadAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return 0;
            var partner = await PartnerRoleOfAsync(userId);
            if (partner == null) return 0;
            return await _db.DirectMessages.CountAsync(m => m.RecipientId == userId && m.ReadAt == null && m.Sender!.Role == partner);
        }
    }
}
