using System.Text.Json;
using DACN.Services.VnPay;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DACN.Controllers
{
    /// <summary>
    /// IPN (Instant Payment Notification): máy chủ VNPay gọi thẳng vào đây để báo kết quả thanh toán,
    /// kể cả khi khách đóng trình duyệt trước khi về trang trả về. Khai báo URL này (https://ten-mien/api/vnpay/ipn)
    /// trong trang quản trị merchant của VNPay; chạy trên localhost thì VNPay không gọi tới được (cần địa chỉ công khai, vd ngrok),
    /// khi đó tiền vẫn được cộng ở trang trả về /Wallet/VnPayReturn. Hai nơi dùng chung 1 hàm xử lý nên không cộng tiền 2 lần.
    /// </summary>
    [ApiController]
    [Route("api/vnpay")]
    [AllowAnonymous]
    public class VnPayIpnController : ControllerBase
    {
        private readonly IVnPayService _vnPay;

        public VnPayIpnController(IVnPayService vnPay)
        {
            _vnPay = vnPay;
        }

        // GET /api/vnpay/ipn?vnp_...
        [HttpGet("ipn")]
        public async Task<IActionResult> Ipn()
        {
            var result = await _vnPay.ProcessCallbackAsync(Request.Query.Select(q => new KeyValuePair<string, string?>(q.Key, q.Value.ToString())));
            // VNPay đọc đúng tên trường RspCode / Message (viết hoa chữ đầu) nên tự serialize, không dùng camelCase mặc định
            return Content(JsonSerializer.Serialize(new { RspCode = result.IpnCode, Message = result.IpnMessage }), "application/json");
        }
    }
}
