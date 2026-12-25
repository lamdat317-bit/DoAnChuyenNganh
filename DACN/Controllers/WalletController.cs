using System.Net;
using System.Security.Claims;
using DACN.Services;
using DACN.Services.VnPay;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DACN.Controllers
{
    /// <summary>
    /// "Internet Banking" của người dùng: xem số tài khoản ảo, số dư, lịch sử giao dịch và nạp tiền
    /// (qua cổng VNPay khi đã cấu hình, hoặc nạp giả lập khi demo).
    /// Controller chỉ gọi <see cref="IBankService"/> / <see cref="IVnPayService"/>, không tự đụng tới số dư.
    /// </summary>
    [Authorize]
    public class WalletController : Controller
    {
        private const int PageSize = 10;
        private readonly IBankService _bank;
        private readonly IVnPayService _vnPay;
        private readonly IWithdrawalService _withdrawals;

        public WalletController(IBankService bank, IVnPayService vnPay, IWithdrawalService withdrawals)
        {
            _bank = bank;
            _vnPay = vnPay;
            _withdrawals = withdrawals;
        }

        private string CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        /// <summary>
        /// Nạp tiền giả lập (tự cộng số dư, không qua ngân hàng): chỉ dùng khi chưa cấu hình VNPay.
        /// Đã có VNPay thì chỉ nạp được qua VNPay.
        /// </summary>
        private bool AllowSimulatedDeposit => !_vnPay.IsConfigured;

        private static string? LocalOrNull(IUrlHelper url, string? returnUrl) =>
            !string.IsNullOrEmpty(returnUrl) && url.IsLocalUrl(returnUrl) ? returnUrl : null;

        // GET /Wallet?page=2
        [HttpGet]
        public async Task<IActionResult> Index(int page = 1)
        {
            var account = await _bank.EnsureAccountAsync(CurrentUserId);
            var statement = await _bank.GetStatementAsync(account.Id, page, PageSize);
            ViewBag.ReturnUrl = LocalOrNull(Url, Request.Query["returnUrl"]);
            ViewBag.VnPayEnabled = _vnPay.IsConfigured;
            ViewBag.Withdrawals = await _withdrawals.GetForUserAsync(CurrentUserId, 5);
            ViewBag.VnPayTopUps = _vnPay.IsConfigured ? await _vnPay.GetRecentTopUpsAsync(CurrentUserId, 5) : new List<DACN.Models.VnPayTopUp>();
            return View(statement);
        }

        // POST /Wallet/Withdraw → gửi yêu cầu rút tiền, tiền được giữ ngay
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Withdraw(long? amount, string? bankBin, string? bankAccountNo, string? bankAccountName)
        {
            var result = await _withdrawals.RequestAsync(CurrentUserId, amount ?? 0, bankBin, bankAccountNo, bankAccountName);
            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            return RedirectToAction(nameof(Index));
        }

        // GET /Wallet/WithdrawalsProcessing → JSON id các yêu cầu rút đang chuyển: trang ví tự tải lại khi có kết quả
        [HttpGet]
        public async Task<IActionResult> WithdrawalsProcessing() =>
            Json((await _withdrawals.GetForUserAsync(CurrentUserId, 5)).Where(w => w.Status == Models.Enums.WithdrawalStatus.Processing).Select(w => w.Id));

        // POST /Wallet/CancelWithdraw → tự hủy yêu cầu đang chờ, tiền về lại ví
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelWithdraw(long id)
        {
            var result = await _withdrawals.CancelAsync(id, CurrentUserId);
            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            return RedirectToAction(nameof(Index));
        }

        /// <summary>
        /// Hạn trả tiền VNPay khi nạp từ trang thanh toán của một đơn đang giữ chỗ: sớm hơn lúc hết giữ chỗ 1 phút để khách còn kịp
        /// quay về bấm thanh toán. null: không phải nạp cho đơn nào, dùng hạn mặc định của cổng.
        /// </summary>
        private async Task<DateTime?> CheckoutDeadlineAsync(string? returnUrl, IBookingService bookings)
        {
            if (returnUrl == null || !returnUrl.StartsWith("/Booking/Checkout", StringComparison.OrdinalIgnoreCase)) return null;
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(returnUrl.Contains('?') ? returnUrl[returnUrl.IndexOf('?')..] : "");
            if (!query.TryGetValue("bookingId", out var value) || !int.TryParse(value, out var bookingId)) return null;
            var booking = await bookings.GetBookingByIdAsync(bookingId);
            if (booking == null || booking.CustomerId != CurrentUserId
                || booking.Status != Models.Enums.BookingStatus.Pending || booking.PaymentStatus != Models.Enums.PaymentStatus.Unpaid) return null;
            var now = DateTime.UtcNow;
            return now.AddSeconds(BookingRules.HoldRemainingSeconds(booking, now)).AddMinutes(-1);
        }

        // POST /Wallet/Deposit (nạp giả lập)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Deposit(long? amount, string? returnUrl)
        {
            if (!AllowSimulatedDeposit)
            {
                TempData["ErrorMessage"] = "Vui lòng nạp tiền qua VNPay.";
                return RedirectToAction(nameof(Index), new { returnUrl });
            }
            if (amount is null)
            {
                TempData["ErrorMessage"] = "Vui lòng nhập số tiền cần nạp.";
                return RedirectToAction(nameof(Index), new { returnUrl });
            }
            try
            {
                var txn = await _bank.DepositAsync(CurrentUserId, amount.Value);
                TempData["SuccessMessage"] = $"Đã nạp {Money.Vnd(txn.Amount)} vào ví. Số dư mới: {Money.Vnd(txn.ToBalanceAfter)}.";
            }
            catch (BankException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction(nameof(Index), new { returnUrl });
            }

            // Nạp tiền từ trang thanh toán (thiếu số dư) thì quay lại trang đó
            if (LocalOrNull(Url, returnUrl) is { } back) return Redirect(back);
            return RedirectToAction(nameof(Index));
        }

        // POST /Wallet/VnPayCreate → chuyển khách sang trang thanh toán VNPay
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VnPayCreate(long? amount, string? returnUrl, [FromServices] IBookingService bookings)
        {
            returnUrl = LocalOrNull(Url, returnUrl);
            if (!_vnPay.IsConfigured)
            {
                TempData["ErrorMessage"] = "Cổng VNPay chưa được cấu hình.";
                return RedirectToAction(nameof(Index), new { returnUrl });
            }
            if (amount is null)
            {
                TempData["ErrorMessage"] = "Vui lòng nhập số tiền cần nạp.";
                return RedirectToAction(nameof(Index), new { returnUrl });
            }
            try
            {
                var paymentUrl = await _vnPay.CreateTopUpUrlAsync(CurrentUserId, amount.Value, ClientIp(), VnPayCallbackUrl(), returnUrl,
                    await CheckoutDeadlineAsync(returnUrl, bookings));
                return Redirect(paymentUrl);
            }
            catch (BankException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction(nameof(Index), new { returnUrl });
            }
        }

        // POST /Wallet/VnPayResume → mở lại trang VNPay của một lần nạp đang chờ (lỡ đóng tab)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VnPayResume(long id)
        {
            var paymentUrl = await _vnPay.GetResumeUrlAsync(CurrentUserId, id, ClientIp(), VnPayCallbackUrl());
            if (paymentUrl != null) return Redirect(paymentUrl);
            TempData["ErrorMessage"] = "Lần nạp này đã có kết quả hoặc đã hết hạn thanh toán. Vui lòng tạo lần nạp mới.";
            return RedirectToAction(nameof(Index));
        }

        // POST /Wallet/VnPayCheck → hỏi lại VNPay kết quả của một lần nạp đang chờ
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VnPayCheck(long id, CancellationToken cancellationToken)
        {
            var result = await _vnPay.ReconcileAsync(id, CurrentUserId, cancellationToken);
            var key = result.IsCredited ? "SuccessMessage"
                : result.Status is VnPayCallbackStatus.StillPending or VnPayCallbackStatus.Unverified ? "WarningMessage"
                : "ErrorMessage";
            TempData[key] = result.Message;
            return RedirectToAction(nameof(Index));
        }

        // GET /Wallet/VnPayPending → JSON id các lần nạp đang chờ: trang ví tự tải lại khi có lần nạp vừa có kết quả
        [HttpGet]
        public async Task<IActionResult> VnPayPending(CancellationToken cancellationToken) =>
            Json(await _vnPay.GetPendingIdsAsync(CurrentUserId, cancellationToken));

        private string VnPayCallbackUrl() => Url.Action(nameof(VnPayReturn), "Wallet", null, Request.Scheme)!;

        // GET /Wallet/VnPayReturn?vnp_...: VNPay chuyển khách về sau khi thanh toán.
        // Không bắt đăng nhập: kết quả được xác thực bằng chữ ký của VNPay, không dựa vào phiên đăng nhập.
        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> VnPayReturn()
        {
            var result = await _vnPay.ProcessCallbackAsync(Request.Query.Select(q => new KeyValuePair<string, string?>(q.Key, q.Value.ToString())));
            var appReturnUrl = LocalOrNull(Url, result.TopUp?.ReturnUrl);

            if (result.IsCredited)
            {
                TempData["SuccessMessage"] = result.Message;
                // Nạp từ trang thanh toán đơn (thiếu số dư) thì quay lại thanh toán tiếp
                if (appReturnUrl != null) return Redirect(appReturnUrl);
                return RedirectToAction(nameof(Index));
            }

            TempData["ErrorMessage"] = result.Message;
            return RedirectToAction(nameof(Index), new { returnUrl = appReturnUrl });
        }

        // GET /Wallet/Account → JSON số tài khoản + số dư (dùng cho trang khác hiển thị nhanh)
        [HttpGet]
        public async Task<IActionResult> Account()
        {
            var a = await _bank.EnsureAccountAsync(CurrentUserId);
            return Json(new { accountNo = a.AccountNo, balance = a.Balance, balanceText = Money.Vnd(a.Balance) });
        }

        /// <summary>Địa chỉ IP của khách gửi kèm cho VNPay (vnp_IpAddr). Chạy trên máy cá nhân (::1) thì gửi 127.0.0.1.</summary>
        private string ClientIp()
        {
            var ip = HttpContext.Connection.RemoteIpAddress;
            if (ip == null || IPAddress.IsLoopback(ip)) return "127.0.0.1";
            return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
        }
    }
}
