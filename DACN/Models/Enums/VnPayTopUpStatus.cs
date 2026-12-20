namespace DACN.Models.Enums
{
    /// <summary>Trạng thái một lần nạp tiền vào ví qua VNPay.</summary>
    public enum VnPayTopUpStatus
    {
        /// <summary>Đã tạo link, khách đang ở trang VNPay và chưa có kết quả.</summary>
        Pending = 1,

        /// <summary>VNPay báo thành công, đã cộng tiền vào ví.</summary>
        Succeeded = 2,

        /// <summary>VNPay báo thất bại / khách hủy: không cộng tiền.</summary>
        Failed = 3,

        /// <summary>
        /// Quá thời hạn thanh toán mà chưa có kết quả: link VNPay không trả tiền được nữa.
        /// Nếu sau đó VNPay báo khách đã trả tiền (báo trễ) thì tiền vẫn được cộng và chuyển sang <see cref="Succeeded"/>.
        /// </summary>
        Expired = 4
    }
}
