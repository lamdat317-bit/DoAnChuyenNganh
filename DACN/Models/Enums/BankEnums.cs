namespace DACN.Models.Enums
{
    /// <summary>Chủ sở hữu tài khoản ngân hàng ảo.</summary>
    public enum BankOwnerType
    {
        User = 1,        // Người dùng (khách hàng, Chủ sân)
        System = 2,      // Tài khoản của nền tảng DatSan247
        CourtOwner = 3   // Chủ sân: nhận tiền khách thanh toán, hoàn tiền khi hủy
    }

    /// <summary>Trạng thái yêu cầu rút tiền từ ví.</summary>
    public enum WithdrawalStatus
    {
        Pending = 1,   // Đã giữ tiền, chờ Chủ sân chuyển khoản (khi tắt cổng chi)
        Paid = 2,      // Tiền đã tới tài khoản nhận (cổng chi báo hoặc Chủ sân xác nhận)
        Rejected = 3,  // Chủ sân từ chối, tiền đã về lại ví
        Cancelled = 4, // Người yêu cầu tự hủy, tiền đã về lại ví
        Processing = 5, // Cổng chi đang chuyển: không hủy được nữa
        Failed = 6     // Cổng chi báo không chuyển được, tiền đã về lại ví
    }

    /// <summary>Loại giao dịch.</summary>
    public enum BankTransactionType
    {
        Deposit = 1,  // Nạp tiền (giả lập)
        Payment = 2,  // Khách thanh toán đơn đặt sân → ví chủ sân
        Refund = 3,   // Chủ sân hoàn tiền đơn bị hủy hoặc bị khiếu nại → ví khách
        PriceAdjustment = 4, // Đơn chuyển sang sân rẻ hơn: hoàn phần chênh lệch → ví khách
        Withdrawal = 5,      // Yêu cầu rút tiền: ví người dùng → tài khoản SYSTEM giữ
        WithdrawalReturn = 6 // Yêu cầu rút bị từ chối / tự hủy: SYSTEM → trả lại ví
    }
}
