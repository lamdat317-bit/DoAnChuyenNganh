namespace DACN.Models.Enums
{
    public enum PaymentStatus
    {
        Unpaid = 1,               // Chưa thanh toán
        Paid = 2,                 // Đã thanh toán (đã được xác nhận)
        // 3: bỏ từ bản dùng ví (trước là "chờ xác nhận biên lai chuyển khoản"); không dùng lại số này
        RefundPending = 4,        // Đơn đã trả tiền bị hủy, chờ chủ sân hoàn tiền
        Refunded = 5              // Đã hoàn tiền cho khách
    }
}
