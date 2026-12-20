using System.Net;
using DACN.Models;
using DACN.Models.Enums;
using DACN.Services.VnPay;

namespace DACN.Tests
{
    /// <summary>Ký / kiểm tra chữ ký dữ liệu trao đổi với cổng VNPay và mã trả lời IPN.</summary>
    public class VnPaySignerTests
    {
        private const string Secret = "TESTSECRETKEY123";

        private static Dictionary<string, string?> SampleRequest() => new()
        {
            ["vnp_Version"] = "2.1.0",
            ["vnp_Command"] = "pay",
            ["vnp_TmnCode"] = "TESTTMN1",
            ["vnp_Amount"] = "20000000",
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = "261216153000123456",
            ["vnp_OrderInfo"] = "Nap tien vao vi DatSan247 tai khoan 970412345678 so tien 200000",
            ["vnp_OrderType"] = "other",
            ["vnp_Locale"] = "vn",
            ["vnp_ReturnUrl"] = "https://localhost:7279/Wallet/VnPayReturn",
            ["vnp_IpAddr"] = "127.0.0.1",
            ["vnp_CreateDate"] = "20261216153000",
            ["vnp_ExpireDate"] = "20261216154500"
        };

        /// <summary>Tách query string của URL thành danh sách tham số đã giải mã (như ASP.NET đọc Request.Query).</summary>
        private static List<KeyValuePair<string, string?>> ParseQuery(string url) =>
            url[(url.IndexOf('?') + 1)..].Split('&')
                .Select(p => p.Split('=', 2))
                .Select(kv => new KeyValuePair<string, string?>(WebUtility.UrlDecode(kv[0]), WebUtility.UrlDecode(kv[1])))
                .ToList();

        [Fact]
        public void HmacSha512_MatchesKnownTestVector()
        {
            // Giá trị chuẩn của HMAC-SHA512 (key "key", câu "The quick brown fox...")
            Assert.Equal(
                "b42af09057bac1e2d41708e48a902e09b5ff7f12ab428a4fe86653c73dd248fb82f948a549f7b791a5b41915ee4d1ec3935357e4e2317250d0372afa2ebeeb3a",
                VnPaySigner.HmacSha512("key", "The quick brown fox jumps over the lazy dog"));
        }

        [Fact]
        public void BuildSignData_SortsByName_SkipsEmptyAndHash_EncodesLikeVnPaySample()
        {
            var data = VnPaySigner.BuildSignData(new Dictionary<string, string?>
            {
                ["vnp_TxnRef"] = "123",
                ["vnp_Amount"] = "1000000",
                ["vnp_BankCode"] = "",
                ["vnp_OrderInfo"] = "Nap tien: 9704",
                ["vnp_SecureHash"] = "abc",
                ["vnp_SecureHashType"] = "HmacSHA512",
                ["other"] = "bo qua"
            });

            // Theo thứ tự tên, khoảng trắng thành "+", dấu ":" thành %3A; bỏ giá trị rỗng, chữ ký và tham số không phải vnp_
            Assert.Equal("vnp_Amount=1000000&vnp_OrderInfo=Nap+tien%3A+9704&vnp_TxnRef=123", data);
        }

        [Fact]
        public void BuildSignData_UsesOrdinalOrder()
        {
            // So sánh Ordinal: chữ hoa đứng trước chữ thường (vnp_TxnRef trước vnp_ tên bắt đầu bằng chữ thường)
            var data = VnPaySigner.BuildSignData(new Dictionary<string, string?> { ["vnp_a"] = "1", ["vnp_B"] = "2" });
            Assert.Equal("vnp_B=2&vnp_a=1", data);
        }

        [Fact]
        public void CreatePaymentUrl_RoundTrip_VerifiesWithSameSecret()
        {
            var url = VnPaySigner.CreatePaymentUrl("https://sandbox.vnpayment.vn/paymentv2/vpcpay.html", SampleRequest(), Secret);

            Assert.StartsWith("https://sandbox.vnpayment.vn/paymentv2/vpcpay.html?", url);
            var query = ParseQuery(url);
            Assert.Equal(128, query.Single(p => p.Key == "vnp_SecureHash").Value!.Length);
            Assert.True(VnPaySigner.Verify(query, Secret));
        }

        [Fact]
        public void Verify_FailsWhenAmountIsTampered()
        {
            var query = ParseQuery(VnPaySigner.CreatePaymentUrl("https://x/pay", SampleRequest(), Secret));
            var tampered = query.Select(p => p.Key == "vnp_Amount" ? new KeyValuePair<string, string?>(p.Key, "100") : p).ToList();

            Assert.False(VnPaySigner.Verify(tampered, Secret));
        }

        [Fact]
        public void Verify_FailsWithWrongSecret_MissingHash_OrEmptySecret()
        {
            var query = ParseQuery(VnPaySigner.CreatePaymentUrl("https://x/pay", SampleRequest(), Secret));

            Assert.False(VnPaySigner.Verify(query, "WRONGSECRET"));
            Assert.False(VnPaySigner.Verify(query.Where(p => p.Key != "vnp_SecureHash"), Secret));
            Assert.False(VnPaySigner.Verify(query, ""));
        }

        [Fact]
        public void Verify_AcceptsUppercaseHash_AndIgnoresSecureHashType()
        {
            var query = ParseQuery(VnPaySigner.CreatePaymentUrl("https://x/pay", SampleRequest(), Secret))
                .Select(p => p.Key == "vnp_SecureHash" ? new KeyValuePair<string, string?>(p.Key, p.Value!.ToUpperInvariant()) : p)
                .Append(new KeyValuePair<string, string?>("vnp_SecureHashType", "HmacSHA512"))
                .ToList();

            Assert.True(VnPaySigner.Verify(query, Secret));
        }

        [Theory]
        [InlineData(VnPayCallbackStatus.Succeeded, "00")]
        [InlineData(VnPayCallbackStatus.PaymentFailed, "00")]
        [InlineData(VnPayCallbackStatus.AlreadyProcessed, "02")]
        [InlineData(VnPayCallbackStatus.NotFound, "01")]
        [InlineData(VnPayCallbackStatus.InvalidAmount, "04")]
        [InlineData(VnPayCallbackStatus.InvalidSignature, "97")]
        [InlineData(VnPayCallbackStatus.Error, "99")]
        public void IpnCode_FollowsVnPaySpec(VnPayCallbackStatus status, string expected)
        {
            Assert.Equal(expected, new VnPayCallbackResult(status, "").IpnCode);
        }

        [Fact]
        public void IsCredited_OnlyWhenMoneyIsInWallet()
        {
            Assert.True(new VnPayCallbackResult(VnPayCallbackStatus.Succeeded, "").IsCredited);
            Assert.True(new VnPayCallbackResult(VnPayCallbackStatus.AlreadyProcessed, "", new VnPayTopUp { Status = VnPayTopUpStatus.Succeeded }).IsCredited);
            Assert.False(new VnPayCallbackResult(VnPayCallbackStatus.AlreadyProcessed, "", new VnPayTopUp { Status = VnPayTopUpStatus.Failed }).IsCredited);
            Assert.False(new VnPayCallbackResult(VnPayCallbackStatus.PaymentFailed, "").IsCredited);
            Assert.False(new VnPayCallbackResult(VnPayCallbackStatus.InvalidSignature, "").IsCredited);
        }

        [Fact]
        public void DescribeResponse_KnownAndUnknownCodes()
        {
            Assert.Equal("Bạn đã hủy giao dịch.", VnPayService.DescribeResponse("24"));
            Assert.Contains("mã 42", VnPayService.DescribeResponse("42"));
            Assert.Equal("Đã hết thời gian chờ thanh toán.", VnPayService.DescribeResponse("15")); // VNPay gửi mã 15 khi khách để quá giờ
        }
    }
}
