using System.Net.Mail;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DACN.Areas.Admin.Controllers
{
    /// <summary>
    /// Trang cấu hình máy chủ gửi email thật (Gmail SMTP...) và gửi thư thử.
    /// ĐANG TẮT trên web theo yêu cầu: cấu hình SMTP nằm trong code (mục "Smtp" của smtp.local.json / appsettings.json).
    /// Muốn bật lại trang này thì bỏ [NonController] và thêm lại link ở _ManageNav.
    /// </summary>
    [NonController]
    [Area("Admin")]
    [Authorize(Roles = AppRoles.Owner)]
    public class MailController : Controller
    {
        private readonly SmtpSettingsStore _store;
        private readonly IAppEmailSender _email;
        private readonly UserManager<ApplicationUser> _userManager;

        public MailController(SmtpSettingsStore store, IAppEmailSender email, UserManager<ApplicationUser> userManager)
        {
            _store = store;
            _email = email;
            _userManager = userManager;
        }

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var current = _store.Current();
            ViewBag.HasPassword = current.Password != null;
            ViewBag.ConfigError = current.Validate();
            // Mặc định gửi thư thử cho chính tài khoản gửi (email Admin demo là địa chỉ giả, không nhận được thư)
            ViewBag.TestTo = TempData["TestTo"] as string ?? current.User ?? (await _userManager.GetUserAsync(User))?.Email;
            current.Password = null; // không bao giờ đưa mật khẩu ra trang
            return View(current);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Index(SmtpSettings model, string? submit, string? testTo, bool clearPassword = false)
        {
            var current = _store.Current();
            // Ô mật khẩu để trống = giữ mật khẩu đã lưu (trừ khi chọn xóa)
            if (string.IsNullOrWhiteSpace(model.Password))
            {
                model.Password = clearPassword ? null : current.Password;
            }
            model = model.Normalized();

            if (model.Validate() is { } error)
            {
                TempData["ErrorMessage"] = error;
                ViewBag.HasPassword = current.Password != null;
                ViewBag.ConfigError = error;
                ViewBag.TestTo = testTo;
                model.Password = null;
                return View(model);
            }

            await _store.SaveAsync(model);

            if (submit != "test")
            {
                TempData["SuccessMessage"] = model.IsConfigured
                    ? "Đã lưu cấu hình email. Hệ thống sẽ gửi email thật từ bây giờ."
                    : "Đã tắt gửi email thật (để trống Máy chủ SMTP). Email chỉ được lưu trong Hộp thư.";
                return RedirectToAction(nameof(Index));
            }

            TempData["TestTo"] = testTo;
            if (!model.IsConfigured)
            {
                TempData["ErrorMessage"] = "Nhập máy chủ SMTP trước khi gửi thử.";
            }
            else if (string.IsNullOrWhiteSpace(testTo) || !MailAddress.TryCreate(testTo.Trim(), out _))
            {
                TempData["ErrorMessage"] = "Đã lưu cấu hình. Nhập địa chỉ nhận thư thử hợp lệ để gửi thử.";
            }
            else
            {
                var to = testTo.Trim();
                var body = $@"<div style=""font-family:Segoe UI,Arial,sans-serif;max-width:520px;margin:auto;border:1px solid #e5e9f0;border-radius:12px;overflow:hidden"">
<div style=""background:#16a34a;color:#fff;padding:16px 20px;font-weight:700;font-size:18px"">DatSan247</div>
<div style=""padding:20px;color:#0f172a""><p><strong>Kết nối email thành công!</strong></p>
<p>Đây là thư thử từ trang Hệ thống → Cấu hình email. Từ giờ hệ thống sẽ gửi email thật: đặt lại mật khẩu, xác nhận thanh toán, hoàn tiền, nhắc lịch chơi...</p>
<p style=""color:#64748b;font-size:13px"">Máy chủ: {System.Net.WebUtility.HtmlEncode(model.Host)}:{model.Port} · Người gửi: {System.Net.WebUtility.HtmlEncode(model.FromAddress)}</p></div></div>";

                var sent = await _email.SendAsync(to, "DatSan247 · Thư thử cấu hình email", body);
                if (sent)
                    TempData["SuccessMessage"] = $"Đã gửi thư thử tới {to}. Kiểm tra hộp thư (cả mục Spam/Quảng cáo).";
                else
                    TempData["ErrorMessage"] = _email.LastError ?? "Gửi thư thử thất bại.";
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
