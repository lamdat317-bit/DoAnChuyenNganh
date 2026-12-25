using DACN.Models.Enums;

namespace DACN.Services
{
    /// <summary>Định dạng tiền VND và nhãn giao dịch dùng chung cho các màn hình ví.</summary>
    public static class Money
    {
        /// <summary>
        /// 150000 → "150.000 ₫". Giữa số và ₫ là khoảng trắng không ngắt dòng (\u00A0)
        /// để số tiền không bị tách "3.500.000 / ₫" khi ô hẹp.
        /// </summary>
        public static string Vnd(long amount) => $"{amount:N0}\u00A0₫";

        public static string Vnd(decimal amount) => $"{amount:N0}\u00A0₫";

        /// <summary>Tiền đặt sân lưu decimal(18,2) nhưng luôn là số đồng chẵn: đổi sang số nguyên để chuyển tiền.</summary>
        public static long ToVnd(decimal amount)
        {
            if (amount < 0 || amount != decimal.Truncate(amount))
                throw new BankException($"Số tiền {amount} không hợp lệ (phải là số đồng nguyên, không âm).");
            return (long)amount;
        }

        public static (string Label, string Tone, string Icon) TypeBadge(BankTransactionType type) => type switch
        {
            BankTransactionType.Deposit => ("Nạp tiền", "success", "bi-box-arrow-in-down"),
            BankTransactionType.Payment => ("Thanh toán", "info", "bi-credit-card"),
            BankTransactionType.Refund => ("Hoàn tiền", "warning", "bi-arrow-counterclockwise"),
            BankTransactionType.PriceAdjustment => ("Hoàn chênh lệch", "warning", "bi-arrow-left-right"),
            BankTransactionType.Withdrawal => ("Rút tiền", "neutral", "bi-box-arrow-up"),
            BankTransactionType.WithdrawalReturn => ("Trả lại tiền rút", "neutral", "bi-arrow-return-left"),
            _ => (type.ToString(), "neutral", "bi-dot")
        };

        public static (string Label, string Tone) WithdrawalBadge(WithdrawalStatus status) => status switch
        {
            WithdrawalStatus.Pending => ("Chờ chuyển khoản", "warning"),
            WithdrawalStatus.Paid => ("Đã chuyển khoản", "success"),
            WithdrawalStatus.Rejected => ("Bị từ chối", "danger"),
            WithdrawalStatus.Processing => ("Đang chuyển khoản", "info"),
            WithdrawalStatus.Failed => ("Chuyển thất bại", "danger"),
            _ => ("Đã hủy", "neutral")
        };

        public static string OwnerTypeLabel(BankOwnerType type) => type switch
        {
            BankOwnerType.System => "Hệ thống",
            BankOwnerType.CourtOwner => "Chủ sân",
            _ => "Người dùng"
        };
    }
}

namespace DACN.Services
{
    /// <summary>Dữ liệu cho partial _Pager: UrlTemplate chứa "__page__" để thay bằng số trang.</summary>
    public record PagerModel(int Page, int TotalPages, string UrlTemplate)
    {
        public string UrlFor(int page) => UrlTemplate.Replace("__page__", page.ToString());
    }
}
