using System.Text.Json;

namespace DACN.Services.VnPay
{
    /// <summary>VNPay trả lời thế nào khi app hỏi lại kết quả của một lần nạp (API querydr).</summary>
    public enum VnPayQueryOutcome
    {
        /// <summary>Đã thanh toán thành công: phải cộng tiền vào ví.</summary>
        Paid,
        /// <summary>Giao dịch lỗi / bị từ chối: không cộng tiền.</summary>
        Failed,
        /// <summary>Khách chưa thanh toán (chưa hoàn tất hoặc VNPay chưa có giao dịch nào với mã này).</summary>
        NotPaid,
        /// <summary>Chưa biết: mất mạng, VNPay báo lỗi hoặc dữ liệu trả lời sai chữ ký. Giữ nguyên trạng thái, hỏi lại sau.</summary>
        Unknown
    }

    /// <summary>
    /// Tạo yêu cầu và đọc câu trả lời của API truy vấn kết quả thanh toán VNPay (vnp_Command = querydr, v2.1.0).
    /// Khác với link thanh toán, chữ ký ở đây tính trên các giá trị nối bằng dấu | theo thứ tự cố định trong tài liệu:
    /// https://sandbox.vnpayment.vn/apis/docs/truy-van-hoan-tien/querydr&amp;refund.html
    /// Không gọi mạng, không phụ thuộc database nên unit test được.
    /// </summary>
    public static class VnPayQuery
    {
        private static readonly string[] RequestSignOrder =
        {
            "vnp_RequestId", "vnp_Version", "vnp_Command", "vnp_TmnCode", "vnp_TxnRef",
            "vnp_TransactionDate", "vnp_CreateDate", "vnp_IpAddr", "vnp_OrderInfo"
        };

        private static readonly string[] ResponseSignOrder =
        {
            "vnp_ResponseId", "vnp_Command", "vnp_ResponseCode", "vnp_Message", "vnp_TmnCode", "vnp_TxnRef", "vnp_Amount",
            "vnp_BankCode", "vnp_PayDate", "vnp_TransactionNo", "vnp_TransactionType", "vnp_TransactionStatus",
            "vnp_OrderInfo", "vnp_PromotionCode", "vnp_PromotionAmount"
        };

        private static string Sign(IReadOnlyDictionary<string, string?> data, string[] order, string hashSecret) =>
            VnPaySigner.HmacSha512(hashSecret, string.Join("|", order.Select(k => data.TryGetValue(k, out var v) ? v : null)));

        public static string SignRequest(IReadOnlyDictionary<string, string?> data, string hashSecret) => Sign(data, RequestSignOrder, hashSecret);
        public static string SignResponse(IReadOnlyDictionary<string, string?> data, string hashSecret) => Sign(data, ResponseSignOrder, hashSecret);

        /// <param name="transactionDate">vnp_CreateDate đã gửi khi tạo link thanh toán.</param>
        /// <param name="now">Giờ Việt Nam lúc gửi yêu cầu (yyyyMMddHHmmss).</param>
        public static Dictionary<string, string?> BuildRequest(string tmnCode, string hashSecret, string txnRef, string transactionDate, string now)
        {
            var data = new Dictionary<string, string?>
            {
                ["vnp_RequestId"] = Guid.NewGuid().ToString("N"), // 32 ký tự, không trùng trong ngày
                ["vnp_Version"] = "2.1.0",
                ["vnp_Command"] = "querydr",
                ["vnp_TmnCode"] = tmnCode,
                ["vnp_TxnRef"] = txnRef,
                ["vnp_OrderInfo"] = $"Truy van giao dich {txnRef}",
                ["vnp_TransactionDate"] = transactionDate,
                ["vnp_CreateDate"] = now,
                ["vnp_IpAddr"] = "127.0.0.1"
            };
            data[VnPaySigner.SecureHashKey] = SignRequest(data, hashSecret);
            return data;
        }

        /// <summary>JSON trả lời → tên trường / giá trị dạng chuỗi (VNPay có lúc trả số, có lúc trả chuỗi). Không phải JSON object thì rỗng.</summary>
        public static Dictionary<string, string?> ParseResponse(string json)
        {
            var data = new Dictionary<string, string?>(StringComparer.Ordinal);
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return data;
                foreach (var p in doc.RootElement.EnumerateObject())
                    data[p.Name] = p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString();
            }
            catch (JsonException)
            {
                data.Clear(); // vd trang lỗi HTML của máy chủ
            }
            return data;
        }

        /// <summary>
        /// Kết luận từ câu trả lời. vnp_ResponseCode cho biết câu hỏi có được chấp nhận không,
        /// còn kết quả thanh toán nằm ở vnp_TransactionStatus. Chỉ tin "đã trả tiền" / "thất bại" khi đúng chữ ký và đúng mã giao dịch.
        /// </summary>
        public static VnPayQueryOutcome Evaluate(IReadOnlyDictionary<string, string?> response, string tmnCode, string hashSecret, string txnRef)
        {
            string? Get(string key) => response.TryGetValue(key, out var v) ? v : null;

            var code = Get("vnp_ResponseCode");
            if (code == "91") return VnPayQueryOutcome.NotPaid; // khách chưa từng chọn cách thanh toán nên VNPay chưa có giao dịch
            if (code != "00") return VnPayQueryOutcome.Unknown;

            if (Get("vnp_TmnCode") != tmnCode || Get("vnp_TxnRef") != txnRef
                || !VnPaySigner.HashEquals(SignResponse(response, hashSecret), Get(VnPaySigner.SecureHashKey)))
                return VnPayQueryOutcome.Unknown;

            return Get("vnp_TransactionStatus") switch
            {
                "00" => VnPayQueryOutcome.Paid,
                "01" => VnPayQueryOutcome.NotPaid,
                "02" or "04" or "07" => VnPayQueryOutcome.Failed,
                _ => VnPayQueryOutcome.Unknown // 05, 06, 09 là trạng thái hoàn tiền, không dùng trong luồng nạp ví
            };
        }
    }
}
