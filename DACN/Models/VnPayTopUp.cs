using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using DACN.Models.Enums;

namespace DACN.Models
{
    /// <summary>
    /// Một lần nạp tiền vào ví qua cổng VNPay. Tạo ở trạng thái Pending khi chuyển khách sang VNPay;
    /// khi có kết quả từ VNPay (trang trả về, IPN, hoặc app tự hỏi lại) thì chuyển Succeeded (kèm giao dịch nạp tiền trong ví),
    /// Failed, hoặc Expired nếu khách bỏ dở quá thời hạn.
    /// TxnRef duy nhất nên mỗi lần nạp chỉ được cộng tiền đúng 1 lần dù VNPay gọi về nhiều lần.
    /// </summary>
    [Table("VnPayTopUps")]
    public class VnPayTopUp
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public long Id { get; set; }

        /// <summary>Mã tham chiếu gửi sang VNPay (vnp_TxnRef), duy nhất.</summary>
        [Required]
        [StringLength(40)]
        public string TxnRef { get; set; } = string.Empty;

        [Required]
        [StringLength(450)]
        public string UserId { get; set; } = string.Empty;

        [ForeignKey(nameof(UserId))]
        public virtual ApplicationUser? User { get; set; }

        /// <summary>Số tiền nạp (VND, số nguyên). Gửi sang VNPay là Amount × 100.</summary>
        public long Amount { get; set; }

        public VnPayTopUpStatus Status { get; set; } = VnPayTopUpStatus.Pending;

        /// <summary>Trang nội bộ quay về sau khi nạp thành công (vd trang thanh toán đơn đang thiếu tiền).</summary>
        [StringLength(500)]
        public string? ReturnUrl { get; set; }

        /// <summary>vnp_ResponseCode VNPay trả về ("00" = thành công, "24" = khách hủy...).</summary>
        [StringLength(10)]
        public string? ResponseCode { get; set; }

        /// <summary>vnp_TransactionStatus VNPay trả về ("00" = thành công, "01" = chưa hoàn tất).</summary>
        [StringLength(10)]
        public string? TransactionStatus { get; set; }

        /// <summary>Mã giao dịch tại VNPay (vnp_TransactionNo), dùng khi đối soát / khiếu nại.</summary>
        [StringLength(30)]
        public string? VnpTransactionNo { get; set; }

        /// <summary>Ngân hàng khách dùng để thanh toán (vnp_BankCode, vd NCB).</summary>
        [StringLength(30)]
        public string? BankCode { get; set; }

        /// <summary>Giao dịch nạp tiền đã ghi vào ví (khi thành công).</summary>
        public long? BankTransactionId { get; set; }

        [ForeignKey(nameof(BankTransactionId))]
        public virtual BankTransaction? BankTransaction { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Hạn thanh toán trên trang VNPay (UTC). Nạp từ trang thanh toán đơn thì hạn này ngắn hơn thời gian giữ chỗ còn lại của đơn.
        /// </summary>
        public DateTime ExpiresAt { get; set; }

        /// <summary>Lúc nhận kết quả từ VNPay (hoặc lúc chuyển sang Hết hạn).</summary>
        public DateTime? CompletedAt { get; set; }

        /// <summary>Còn phải hỏi lại VNPay: đang chờ, hoặc đã hết hạn nhưng VNPay chưa xác nhận là khách chưa trả tiền.</summary>
        [NotMapped]
        public bool NeedsCheck => Status == VnPayTopUpStatus.Pending
            || (Status == VnPayTopUpStatus.Expired && TransactionStatus == null);
    }
}
