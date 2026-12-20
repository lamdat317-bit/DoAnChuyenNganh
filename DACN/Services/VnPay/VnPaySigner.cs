using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace DACN.Services.VnPay
{
    /// <summary>
    /// Ký và kiểm tra chữ ký dữ liệu trao đổi với cổng thanh toán VNPay (API v2.1.0), làm giống thư viện mẫu C# của VNPay:
    /// lấy các tham số vnp_ có giá trị, sắp xếp theo tên (so sánh Ordinal), mã hóa URL bằng <see cref="WebUtility.UrlEncode"/>,
    /// nối bằng dấu &amp; rồi tính HMAC-SHA512 với khóa bí mật (HashSecret).
    /// Không phụ thuộc database nên unit test được.
    /// </summary>
    public static class VnPaySigner
    {
        public const string SecureHashKey = "vnp_SecureHash";
        public const string SecureHashTypeKey = "vnp_SecureHashType";

        /// <summary>HMAC-SHA512, kết quả dạng hex chữ thường (128 ký tự).</summary>
        public static string HmacSha512(string key, string data)
        {
            using var hmac = new HMACSHA512(Encoding.UTF8.GetBytes(key));
            return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(data))).ToLowerInvariant();
        }

        /// <summary>
        /// Chuỗi dữ liệu để ký: các tham số vnp_ có giá trị (trừ vnp_SecureHash / vnp_SecureHashType),
        /// sắp theo tên, dạng key=value đã mã hóa URL. Tên trùng thì lấy giá trị đầu tiên.
        /// </summary>
        public static string BuildSignData(IEnumerable<KeyValuePair<string, string?>> parameters) =>
            string.Join("&", parameters
                .Where(p => p.Key.StartsWith("vnp_", StringComparison.Ordinal)
                            && p.Key != SecureHashKey && p.Key != SecureHashTypeKey
                            && !string.IsNullOrEmpty(p.Value))
                .GroupBy(p => p.Key, StringComparer.Ordinal)
                .Select(g => g.First())
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => WebUtility.UrlEncode(p.Key) + "=" + WebUtility.UrlEncode(p.Value)));

        /// <summary>Tạo URL chuyển khách sang trang thanh toán VNPay, kèm chữ ký vnp_SecureHash.</summary>
        public static string CreatePaymentUrl(string paymentUrl, IEnumerable<KeyValuePair<string, string?>> parameters, string hashSecret)
        {
            var query = BuildSignData(parameters);
            return $"{paymentUrl}?{query}&{SecureHashKey}={HmacSha512(hashSecret, query)}";
        }

        /// <summary>
        /// Kiểm tra dữ liệu VNPay gửi về (trang trả về / IPN) đúng là do VNPay ký bằng khóa bí mật của mình,
        /// tức không ai sửa số tiền, mã giao dịch hay kết quả trên đường đi.
        /// </summary>
        public static bool Verify(IEnumerable<KeyValuePair<string, string?>> query, string hashSecret)
        {
            var list = query.ToList();
            var received = list.FirstOrDefault(p => p.Key == SecureHashKey).Value;
            if (string.IsNullOrEmpty(received) || string.IsNullOrEmpty(hashSecret)) return false;

            return HashEquals(HmacSha512(hashSecret, BuildSignData(list)), received);
        }

        /// <summary>So sánh chữ ký với thời gian hằng (không lộ chữ ký đúng qua thời gian phản hồi); chữ ký hex không phân biệt hoa thường.</summary>
        public static bool HashEquals(string expected, string? received) =>
            !string.IsNullOrEmpty(received) && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expected),
                Encoding.ASCII.GetBytes(received.ToLowerInvariant()));
    }
}
