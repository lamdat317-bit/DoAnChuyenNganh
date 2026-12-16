using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using DACN.Models.Enums;
using Microsoft.AspNetCore.Identity;

namespace DACN.Models
{
    public class ApplicationUser : IdentityUser
    {
        [Required(ErrorMessage = "Họ và tên không được để trống")]
        [StringLength(100, ErrorMessage = "Họ và tên không vượt quá 100 ký tự")]
        [Display(Name = "Họ và tên")]
        public string FullName { get; set; } = string.Empty;

        [Required]
        [Display(Name = "Vai trò hệ thống")]
        public UserRole Role { get; set; } = UserRole.Customer;

        [Display(Name = "Ngày tạo tài khoản")]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>Lần cuối tài khoản gửi yêu cầu tới web (UTC, ghi tối đa 1 lần/phút). Null: chưa đăng nhập lần nào.</summary>
        [Display(Name = "Truy cập gần nhất")]
        public DateTime? LastSeenAt { get; set; }

        /// <summary>Lần đăng xuất gần nhất (UTC): đăng xuất xong thì không còn tính là đang hoạt động.</summary>
        public DateTime? LastSignedOutAt { get; set; }

        // Navigation Properties
        public virtual ICollection<Facility> Facilities { get; set; } = new List<Facility>();
        public virtual ICollection<Booking> Bookings { get; set; } = new List<Booking>();
        public virtual CustomerProfile? Profile { get; set; }
    }
}
