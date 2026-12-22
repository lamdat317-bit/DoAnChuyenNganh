using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using DACN.Models.Enums;

namespace DACN.Models
{
    /// <summary>
    /// Lịch sử thao tác trên đơn đặt sân: ai thu tiền, ai hủy, ai soát vé, lúc nào.
    /// Chỉ ghi thêm, không sửa / xóa. Tên người thao tác được chụp lại nên vẫn đọc được khi tài khoản bị xóa hoặc đổi tên.
    /// </summary>
    [Table("BookingLogs")]
    public class BookingLog
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public long Id { get; set; }

        public int BookingId { get; set; }

        [ForeignKey(nameof(BookingId))]
        public virtual Booking? Booking { get; set; }

        public BookingLogAction Action { get; set; }

        /// <summary>Tài khoản thao tác (null = hệ thống). Không đặt khóa ngoại để không cản việc xóa tài khoản.</summary>
        [StringLength(450)]
        public string? ActorId { get; set; }

        [Required]
        [StringLength(100)]
        public string ActorName { get; set; } = string.Empty;

        [StringLength(500)]
        public string? Note { get; set; }

        /// <summary>Số tiền mặt nhân viên thu trong thao tác này (chỉ có ở <see cref="BookingLogAction.CashCollected"/>), dùng để đối soát.</summary>
        [Column(TypeName = "decimal(18,2)")]
        public decimal? Amount { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
