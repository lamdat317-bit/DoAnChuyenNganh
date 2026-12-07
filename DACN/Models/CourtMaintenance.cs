using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace DACN.Models
{
    /// <summary>
    /// Lịch bảo trì của 1 sân con: trong khoảng [StartAt, EndAt) sân không nhận đặt.
    /// Lưu theo giờ địa phương (giống BookingDate + StartTime của đơn) nên một lịch bảo trì có thể kéo dài nhiều ngày.
    /// </summary>
    [Table("CourtMaintenances")]
    [Index(nameof(CourtId), nameof(StartAt), nameof(EndAt))]
    public class CourtMaintenance
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int Id { get; set; }

        [Required]
        [Display(Name = "Sân con")]
        public int CourtId { get; set; }

        [ForeignKey(nameof(CourtId))]
        public virtual Court? Court { get; set; }

        [Display(Name = "Bắt đầu bảo trì")]
        public DateTime StartAt { get; set; }

        [Display(Name = "Kết thúc bảo trì")]
        public DateTime EndAt { get; set; }

        [StringLength(300)]
        [Display(Name = "Lý do / nội dung bảo trì")]
        public string? Reason { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [StringLength(450)]
        public string? CreatedBy { get; set; }
    }
}
