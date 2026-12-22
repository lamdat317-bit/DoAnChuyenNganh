using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace DACN.Models
{
    [Table("Bookings")]
    [Index(nameof(CourtId), nameof(BookingDate), nameof(StartTime), nameof(EndTime))]
    [Index(nameof(CustomerId))]
    [Index(nameof(Status))]
    public class Booking
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int Id { get; set; }

        [Required(ErrorMessage = "Mã khách hàng không được để trống")]
        [Display(Name = "Khách hàng")]
        public string CustomerId { get; set; } = string.Empty;

        [ForeignKey(nameof(CustomerId))]
        public virtual ApplicationUser? Customer { get; set; }

        [Required(ErrorMessage = "Mã sân không được để trống")]
        [Display(Name = "Sân")]
        public int CourtId { get; set; }

        [ForeignKey(nameof(CourtId))]
        public virtual Court? Court { get; set; }

        [Required(ErrorMessage = "Ngày đặt sân không được để trống")]
        [Display(Name = "Ngày đặt sân")]
        public DateOnly BookingDate { get; set; }

        [Required(ErrorMessage = "Giờ bắt đầu không được để trống")]
        [Display(Name = "Giờ bắt đầu")]
        public TimeSpan StartTime { get; set; }

        [Required(ErrorMessage = "Giờ kết thúc không được để trống")]
        [Display(Name = "Giờ kết thúc")]
        public TimeSpan EndTime { get; set; }

        [Required(ErrorMessage = "Tổng tiền không được để trống")]
        [Column(TypeName = "decimal(18,2)")]
        [Range(0, 1000000000, ErrorMessage = "Tổng tiền không hợp lệ")]
        [Display(Name = "Tổng số tiền (VNĐ)")]
        public decimal TotalAmount { get; set; }

        [Required]
        [Display(Name = "Trạng thái đặt sân")]
        public BookingStatus Status { get; set; } = BookingStatus.Pending;

        [Required]
        [Display(Name = "Trạng thái thanh toán")]
        public PaymentStatus PaymentStatus { get; set; } = PaymentStatus.Unpaid;

        [Display(Name = "Họ và tên người đặt")]
        [StringLength(100)]
        public string? CustomerName { get; set; }

        [Display(Name = "Số điện thoại liên hệ")]
        [StringLength(20)]
        public string? CustomerPhone { get; set; }

        [Display(Name = "Ghi chú đặt sân")]
        [StringLength(500)]
        public string? Note { get; set; }

        [Display(Name = "Phương thức thanh toán")]
        [StringLength(50)]
        public string? PaymentMethod { get; set; }

        [Display(Name = "Mã giao dịch")]
        [StringLength(100)]
        public string? PaymentTransactionRef { get; set; }

        [Display(Name = "Thời gian thanh toán")]
        public DateTime? PaidAt { get; set; }

        [Display(Name = "Ghi chú giao dịch")]
        [StringLength(500)]
        public string? PaymentNote { get; set; }

        [Display(Name = "Thời gian tạo")]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // ===== Ưu đãi hạng thành viên =====
        /// <summary>Hạng thành viên được giảm giá lúc đặt (null: không được giảm, vd hạng Thường hoặc đơn tại quầy).</summary>
        [Display(Name = "Hạng thành viên khi đặt")]
        public VipTier? MemberTier { get; set; }

        /// <summary>Số tiền sân được giảm theo hạng thành viên, đã trừ sẵn trong <see cref="TotalAmount"/>.</summary>
        [Column(TypeName = "decimal(18,2)")]
        [Display(Name = "Giảm giá thành viên")]
        public decimal DiscountAmount { get; set; }

        // ===== Giá tại quầy =====
        /// <summary>Tiền sân theo bảng giá tại lúc đặt, trước giảm giá (null: đơn cũ, hoặc khung giờ chưa có bảng giá).</summary>
        [Column(TypeName = "decimal(18,2)")]
        [Display(Name = "Tiền sân niêm yết")]
        public decimal? ListedAmount { get; set; }

        /// <summary>Lý do nhân viên thu khác giá niêm yết khi đặt tại quầy.</summary>
        [StringLength(200)]
        [Display(Name = "Lý do giá riêng")]
        public string? PriceReason { get; set; }

        // ===== Hoàn tiền khi hủy đơn đã thanh toán, hoặc Chủ sân hoàn theo khiếu nại sau khi chơi =====
        [Display(Name = "Số tiền hoàn")]
        [Column(TypeName = "decimal(18,2)")]
        public decimal? RefundAmount { get; set; }

        [Display(Name = "Thời gian hoàn tiền")]
        public DateTime? RefundedAt { get; set; }

        [Display(Name = "Ghi chú hoàn tiền")]
        [StringLength(500)]
        public string? RefundNote { get; set; }

        [Display(Name = "Thời gian hủy")]
        public DateTime? CancelledAt { get; set; }

        // ===== Soát vé tại sân =====
        /// <summary>Mã vé ngẫu nhiên 8 ký tự (in trên vé + mã QR). Nhân viên sân quét / nhập mã này để check-in.</summary>
        [StringLength(12)]
        [Display(Name = "Mã check-in")]
        public string? CheckInCode { get; set; } = DACN.Services.TicketCode.New();

        [Display(Name = "Thời gian check-in")]
        public DateTime? CheckedInAt { get; set; }

        [StringLength(450)]
        public string? CheckedInBy { get; set; }

        /// <summary>
        /// Nhân viên ghi nhận khách không đến. Đơn đã thanh toán: giữ tiền, đơn kết thúc (Completed).
        /// Đơn chưa thanh toán: đơn bị hủy (Cancelled), không tính nợ.
        /// </summary>
        [Display(Name = "Khách không đến")]
        public DateTime? NoShowAt { get; set; }

        /// <summary>
        /// Đơn Chủ sân / Quản lý sân đặt hộ khách tại quầy. CustomerId lúc này là tài khoản người nhập đơn,
        /// nên đơn không hiện trong "Lịch đặt của tôi" của họ và không dùng để đánh giá sân.
        /// </summary>
        public bool IsCounterBooking { get; set; }

        /// <summary>
        /// Mã nhóm khi khách đặt nhiều sân con trong cùng 1 lần (vd "G7K2P9QX").
        /// Các đơn cùng nhóm được giữ chỗ và thanh toán chung 1 lần; mỗi đơn vẫn có vé / mã check-in riêng.
        /// </summary>
        [StringLength(20)]
        [Display(Name = "Mã nhóm đơn")]
        public string? GroupCode { get; set; }

        /// <summary>Ghi chú khi chủ sân chuyển đơn sang sân con khác (vd "Chuyển từ Sân 5A sang Sân 5B").</summary>
        [StringLength(300)]
        [Display(Name = "Ghi chú chuyển sân")]
        public string? TransferNote { get; set; }

        /// <summary>Đã gửi thông báo nhắc lịch trước giờ chơi (tránh nhắc lặp).</summary>
        public DateTime? ReminderSentAt { get; set; }

        [Timestamp]
        [Display(Name = "Khóa phiên đồng thời (Optimistic Concurrency)")]
        public byte[]? RowVersion { get; set; }

        // Navigation Properties
        public virtual ICollection<BookingServiceDetail> ServiceDetails { get; set; } = new List<BookingServiceDetail>();
    }
}
