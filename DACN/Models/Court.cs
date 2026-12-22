using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace DACN.Models
{
    [Table("Courts")]
    [Index(nameof(FacilityId))]
    public class Court
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int Id { get; set; }

        [Required(ErrorMessage = "Mã cụm sân không được để trống")]
        [Display(Name = "Cụm sân")]
        public int FacilityId { get; set; }

        [ForeignKey(nameof(FacilityId))]
        public virtual Facility? Facility { get; set; }

        [Required(ErrorMessage = "Tên sân không được để trống")]
        [StringLength(100, ErrorMessage = "Tên sân không vượt quá 100 ký tự")]
        [Display(Name = "Tên sân con")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Loại sân ("Sân 5 người", "Sân 7 người", "Tiêu chuẩn", "VIP"...). Khi sân bảo trì, đơn chỉ được tự chuyển
        /// sang sân cùng loại (xem <see cref="Services.CourtTypes"/>).
        /// </summary>
        [Required(ErrorMessage = "Loại sân không được để trống")]
        [StringLength(50, ErrorMessage = "Loại sân không vượt quá 50 ký tự")]
        [Display(Name = "Loại sân")]
        public string CourtType { get; set; } = Services.CourtTypes.Default;

        [Display(Name = "Trạng thái hoạt động")]
        public bool IsActive { get; set; } = true;

        // Navigation Properties
        public virtual ICollection<TimeSlot> TimeSlots { get; set; } = new List<TimeSlot>();
        public virtual ICollection<Booking> Bookings { get; set; } = new List<Booking>();
        public virtual ICollection<CourtMaintenance> Maintenances { get; set; } = new List<CourtMaintenance>();
    }
}
