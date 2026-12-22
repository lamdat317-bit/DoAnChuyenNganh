using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using DACN.Models.Enums;

namespace DACN.Models
{
    /// <summary>
    /// Yêu cầu rút tiền từ ví về tài khoản ngân hàng. Lúc gửi yêu cầu, tiền được chuyển ngay từ ví sang tài khoản SYSTEM để giữ,
    /// nên người dùng không tiêu trùng khoản đang rút. Chủ sân chuyển khoản bên ngoài rồi bấm xác nhận;
    /// từ chối hoặc người dùng tự hủy thì tiền quay lại ví.
    /// </summary>
    [Table("WalletWithdrawals")]
    public class WalletWithdrawal
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public long Id { get; set; }

        [Required]
        [StringLength(450)]
        public string UserId { get; set; } = string.Empty;

        [ForeignKey(nameof(UserId))]
        public virtual ApplicationUser? User { get; set; }

        /// <summary>Số tiền rút (VND, số nguyên, &gt; 0).</summary>
        public long Amount { get; set; }

        [Required]
        [StringLength(100)]
        public string BankName { get; set; } = string.Empty;

        [Required]
        [StringLength(30)]
        public string BankAccountNo { get; set; } = string.Empty;

        [Required]
        [StringLength(100)]
        public string BankAccountName { get; set; } = string.Empty;

        public WithdrawalStatus Status { get; set; } = WithdrawalStatus.Pending;

        /// <summary>Giao dịch giữ tiền (ví → SYSTEM).</summary>
        public long HoldTransactionId { get; set; }

        [ForeignKey(nameof(HoldTransactionId))]
        public virtual BankTransaction? HoldTransaction { get; set; }

        /// <summary>Giao dịch trả lại ví khi bị từ chối / tự hủy.</summary>
        public long? ReturnTransactionId { get; set; }

        [ForeignKey(nameof(ReturnTransactionId))]
        public virtual BankTransaction? ReturnTransaction { get; set; }

        /// <summary>Mã chuyển khoản (khi đã chuyển) hoặc lý do từ chối.</summary>
        [StringLength(300)]
        public string? Note { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? ProcessedAt { get; set; }

        /// <summary>Người xử lý (không đặt khóa ngoại để không cản việc xóa tài khoản).</summary>
        [StringLength(450)]
        public string? ProcessedById { get; set; }
    }
}
