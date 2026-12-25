using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using DACN.Models.Enums;

namespace DACN.Models
{
    /// <summary>
    /// Yêu cầu rút tiền từ ví về tài khoản ngân hàng. Lúc gửi yêu cầu, tiền được chuyển ngay từ ví sang tài khoản SYSTEM để giữ,
    /// nên người dùng không tiêu trùng khoản đang rút. Cổng chi tự chuyển khoản, hoặc Chủ sân chuyển bên ngoài rồi bấm xác nhận;
    /// chuyển thất bại, bị từ chối hoặc người dùng tự hủy thì tiền quay lại ví.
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

        /// <summary>Mã BIN ngân hàng nhận. Trống ở các yêu cầu cũ (khách tự gõ tên ngân hàng): chỉ chuyển tay được.</summary>
        [StringLength(10)]
        public string? BankBin { get; set; }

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

        /// <summary>Mã lệnh chi gửi cho cổng chi, không đổi trong suốt vòng đời yêu cầu để gửi lại cũng không chuyển tiền hai lần.</summary>
        [StringLength(40)]
        public string? PayoutRef { get; set; }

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

        /// <summary>Người xử lý, trống khi cổng chi tự xác nhận (không đặt khóa ngoại để không cản việc xóa tài khoản).</summary>
        [StringLength(450)]
        public string? ProcessedById { get; set; }
    }
}
