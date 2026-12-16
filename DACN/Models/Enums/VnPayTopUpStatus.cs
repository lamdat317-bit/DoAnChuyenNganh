namespace DACN.Models.Enums
{
    /// <summary>Trạng thái một lần nạp tiền vào ví qua VNPay.</summary>
    public enum VnPayTopUpStatus
    {
        /// <summary>Đã tạo link, khách đang ở trang VNPay (hoặc bỏ dở).</summary>
        Pending = 1,

        /// <summary>VNPay báo thành công, đã cộng tiền vào ví.</summary>
        Succeeded = 2,

        /// <summary>VNPay báo thất bại / khách hủy: không cộng tiền.</summary>
        Failed = 3
    }
}
