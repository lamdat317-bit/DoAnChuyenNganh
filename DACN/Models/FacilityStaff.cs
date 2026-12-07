using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace DACN.Models
{
    /// <summary>
    /// Chủ sân giao một tài khoản Quản lý sân phụ trách một cụm sân.
    /// Một quản lý có thể phụ trách nhiều cụm sân, một cụm sân có thể có nhiều quản lý (chia ca).
    /// </summary>
    [Table("FacilityStaffs")]
    public class FacilityStaff
    {
        public int FacilityId { get; set; }

        [ForeignKey(nameof(FacilityId))]
        public virtual Facility? Facility { get; set; }

        [Required]
        public string UserId { get; set; } = string.Empty;

        [ForeignKey(nameof(UserId))]
        public virtual ApplicationUser? User { get; set; }

        public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
    }
}
