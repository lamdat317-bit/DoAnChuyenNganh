namespace DACN.Models.Enums
{
    /// <summary>Thao tác được ghi vào lịch sử đơn đặt sân (bảng BookingLogs).</summary>
    public enum BookingLogAction
    {
        CounterCreated = 1,       // Tạo đơn tại quầy
        Confirmed = 2,            // Xác nhận đơn
        CashCollected = 3,        // Thu tiền mặt tại quầy
        // 4, 5: bỏ cùng luồng biên lai chuyển khoản (xác nhận / từ chối); không dùng lại hai số này
        Completed = 6,            // Đánh dấu hoàn thành
        CheckedIn = 7,            // Soát vé
        NoShow = 8,               // Khách không đến
        CourtTransferred = 9,     // Chuyển sang sân con khác
        CancelledByCustomer = 10, // Khách tự hủy
        CancelledByStaff = 11,    // Chủ sân / Quản lý sân hủy
        Refunded = 12,            // Hoàn tiền cho khách
        Reopened = 13,            // Mở lại đơn đã hủy
        NoShowUndone = 14,        // Bỏ ghi nhận khách không đến
        ComplaintRefunded = 15    // Chủ sân hoàn tiền theo khiếu nại sau khi chơi
    }
}
