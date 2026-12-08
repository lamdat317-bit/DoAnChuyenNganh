using System;
using System.ComponentModel.DataAnnotations;

namespace DACN.Models
{
    /// <summary>
    /// Tin nhắn nội bộ giữa Chủ sân và Quản lý sân (trang Quản lý sân › Tin nhắn).
    /// Khách hàng không dùng được chức năng này.
    /// </summary>
    public class DirectMessage
    {
        public const int MaxLength = 2000;

        public int Id { get; set; }

        [Required]
        public string SenderId { get; set; } = string.Empty;
        public virtual ApplicationUser? Sender { get; set; }

        [Required]
        public string RecipientId { get; set; } = string.Empty;
        public virtual ApplicationUser? Recipient { get; set; }

        [Required, StringLength(MaxLength)]
        public string Content { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>Thời điểm người nhận mở cuộc trò chuyện (null = chưa đọc).</summary>
        public DateTime? ReadAt { get; set; }
    }
}
