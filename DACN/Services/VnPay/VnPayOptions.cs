namespace DACN.Services.VnPay
{
    /// <summary>
    /// Cấu hình cổng thanh toán VNPay (mục "VnPay"). Mã website (TmnCode) và khóa bí mật (HashSecret) lấy khi đăng ký
    /// tài khoản sandbox miễn phí của VNPay; lưu bằng user-secrets (máy cá nhân) hoặc biến môi trường VnPay__TmnCode,
    /// VnPay__HashSecret (máy chủ), KHÔNG ghi vào appsettings.json để khỏi lộ khóa lên GitHub.
    /// </summary>
    public class VnPayOptions
    {
        public const string SectionName = "VnPay";

        /// <summary>Mã website (vnp_TmnCode) VNPay cấp.</summary>
        public string TmnCode { get; set; } = string.Empty;

        /// <summary>Khóa bí mật để ký / kiểm tra chữ ký (vnp_HashSecret).</summary>
        public string HashSecret { get; set; } = string.Empty;

        /// <summary>Trang thanh toán. Mặc định là môi trường sandbox (tiền giả, thẻ test).</summary>
        public string PaymentUrl { get; set; } = "https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html";

        /// <summary>
        /// API truy vấn kết quả giao dịch (querydr), dùng để hỏi lại VNPay khi khách không quay về trang trả về.
        /// Phải cùng môi trường với <see cref="PaymentUrl"/>: chạy thật thì đổi cả hai.
        /// </summary>
        public string QueryUrl { get; set; } = "https://sandbox.vnpaytest.vn/merchant_webapi/api/transaction";

        /// <summary>Thời gian khách được phép hoàn tất thanh toán trên trang VNPay (vnp_ExpireDate).</summary>
        public int ExpireMinutes { get; set; } = 15;

        public bool IsConfigured => !string.IsNullOrWhiteSpace(TmnCode) && !string.IsNullOrWhiteSpace(HashSecret);
    }
}
