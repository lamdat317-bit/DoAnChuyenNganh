namespace DACN.Services
{
    /// <summary>
    /// Các con số của ví / thanh toán / hoàn tiền, gom về 1 chỗ để dễ chỉnh.
    /// Tiền tính bằng đồng VND (số nguyên).
    /// </summary>
    public static class PaymentPolicy
    {
        // ----- Nạp tiền (giả lập) -----
        public const long MinDeposit = 10_000;
        public const long MaxDeposit = 50_000_000;

        // ----- Rút tiền -----
        public const long MinWithdrawal = 50_000;
        public const long MaxWithdrawal = 50_000_000;

        // ----- Hoàn tiền theo khiếu nại -----
        /// <summary>Chủ sân hoàn tiền theo khiếu nại được trong ngần này ngày sau khi kết thúc giờ chơi.</summary>
        public const int ComplaintRefundDays = 7;

        // ----- Giữ chỗ -----
        /// <summary>Trong 24 giờ, một tài khoản bỏ (không thanh toán) ngần này lượt giữ chỗ thì tạm không đặt online được.</summary>
        public const int MaxAbandonedHoldsPerDay = 5;

        /// <summary>Đơn PENDING chưa thanh toán quá ngần này phút thì tự hủy để nhả sân.</summary>
        public const int HoldMinutes = 15;

        // ----- Hủy & hoàn tiền (khách tự hủy) -----
        /// <summary>Hủy trước giờ chơi ≥ ngần này tiếng: hoàn 100%.</summary>
        public const int FullRefundHours = 12;
        /// <summary>Hủy trước giờ chơi từ ngần này tiếng tới dưới <see cref="FullRefundHours"/>: hoàn <see cref="PartialRefundPercent"/>%.</summary>
        public const int PartialRefundHours = 6;
        public const int PartialRefundPercent = 50;
        // Dưới PartialRefundHours tiếng: không hoàn tiền (0%).
        /// <summary>
        /// Đổi ý ngay: hủy trong ngần này phút sau khi thanh toán thì hoàn 100% dù đặt sát giờ
        /// (miễn là chưa tới giờ chơi), để khách đặt nhầm không mất trắng tiền.
        /// </summary>
        public const int FreeCancelMinutesAfterPayment = 10;

        /// <summary>% hoàn tiền khi khách tự hủy, theo số giờ còn lại tới giờ chơi.</summary>
        public static int RefundPercent(double hoursBeforeStart) =>
            hoursBeforeStart >= FullRefundHours ? 100
            : hoursBeforeStart >= PartialRefundHours ? PartialRefundPercent
            : 0;

        /// <summary>% hoàn tiền khi khách tự hủy, có tính khoảng đổi ý ngay sau khi thanh toán.</summary>
        public static int RefundPercent(double hoursBeforeStart, double? minutesSincePaid) =>
            minutesSincePaid <= FreeCancelMinutesAfterPayment ? 100 : RefundPercent(hoursBeforeStart);

        /// <summary>Số tiền hoàn (làm tròn xuống tới đồng).</summary>
        public static long RefundAmount(long paid, int percent) => paid * percent / 100;
    }
}
