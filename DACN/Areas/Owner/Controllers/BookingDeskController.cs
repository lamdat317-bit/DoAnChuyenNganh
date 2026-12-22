using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.DTOs;
using DACN.Models.Enums;
using DACN.Models.ViewModels;
using DACN.Repositories;
using DACN.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace DACN.Areas.Owner.Controllers
{
    /// <summary>Đơn đặt sân tại quầy: danh sách đơn, thu tiền, đặt hộ, chuyển sân, khách không đến và soát vé.</summary>
    public class BookingDeskController : FacilityAreaController
    {
        private readonly IBookingService _bookingService;
        private readonly ICourtOperationsService _courtOps;

        public BookingDeskController(IUnitOfWork unitOfWork, INotificationService notifications, IBookingService bookingService, ICourtOperationsService courtOps)
            : base(unitOfWork, notifications)
        {
            _bookingService = bookingService;
            _courtOps = courtOps;
        }

        // 6. Quản Lý Đơn Đặt Sân của Cơ Sở (Bookings Manager)
        [HttpGet]
        public async Task<IActionResult> Bookings(int? facilityId, string? status, string? date, string? q, int page = 1)
        {
            const int pageSize = 20;
            var facilities = await ManagedFacilities().ToListAsync();

            var facilityIds = facilities.Select(f => f.Id).ToList();

            var query = FilterBookings(facilityIds, facilityId, status, date, q);
            if (!string.IsNullOrEmpty(date) && DateOnly.TryParse(date, out _)) ViewBag.SelectedDate = date;
            if (!string.IsNullOrEmpty(status)) ViewBag.SelectedStatus = status;
            if (!string.IsNullOrWhiteSpace(q)) ViewBag.Keyword = q;

            // Số đơn cần xử lý (hiện huy hiệu trên tab lọc)
            var scope = _unitOfWork.Bookings.Query().Where(b => b.Court != null && facilityIds.Contains(b.Court.FacilityId));
            ViewBag.RefundCount = await scope.CountAsync(b => b.PaymentStatus == PaymentStatus.RefundPending);
            ViewBag.OverdueCount = await OverdueUnpaid(scope).CountAsync();

            var totalCount = await query.CountAsync();
            // Doanh thu thực: đơn đã trả còn hiệu lực + phần tiền giữ lại của đơn hủy chỉ hoàn một phần (khớp BookingRules.RevenueOf)
            ViewBag.TotalAmount = await query.SelectRevenue().SumAsync(r => (decimal?)r.Revenue) ?? 0;
            ViewBag.UnpaidCount = await query.CountAsync(b => b.PaymentStatus == PaymentStatus.Unpaid && b.Status != BookingStatus.Cancelled);

            page = Math.Max(1, page);
            var bookings = await query
                .OrderByDescending(b => b.BookingDate)
                .ThenByDescending(b => b.StartTime)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.CancelledByCustomer = await BookingAudit.CancelledByCustomerAsync(_unitOfWork.Context, bookings);
            ViewBag.Page = page;
            ViewBag.TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
            ViewBag.TotalCount = totalCount;
            ViewBag.Facilities = facilities;
            ViewBag.SelectedFacilityId = facilityId;

            return View(bookings);
        }

        /// <summary>Đơn đã qua giờ chơi mà chưa thu tiền và cũng chưa ghi nhận khách không đến: nhân viên cần xử lý.</summary>
        private static IQueryable<Booking> OverdueUnpaid(IQueryable<Booking> query)
        {
            var now = VnTime.Now;
            var today = DateOnly.FromDateTime(now);
            var nowTime = now.TimeOfDay;
            return query.Where(b => b.PaymentStatus == PaymentStatus.Unpaid
                && (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed)
                && (b.BookingDate < today || (b.BookingDate == today && b.EndTime <= nowTime)));
        }

        /// <summary>Lọc đơn đặt sân theo cụm sân, trạng thái, ngày và từ khóa (dùng chung cho danh sách và xuất file).</summary>
        private IQueryable<Booking> FilterBookings(List<int> facilityIds, int? facilityId, string? status, string? date, string? q)
        {
            var query = _unitOfWork.Bookings.Query()
                .Include(b => b.Customer)
                .Include(b => b.Court)
                    .ThenInclude(c => c!.Facility)
                .Where(b => b.Court != null && facilityIds.Contains(b.Court.FacilityId))
                .AsQueryable();

            if (facilityId.HasValue && facilityId.Value > 0)
            {
                query = query.Where(b => b.Court != null && b.Court.FacilityId == facilityId.Value);
            }

            if (!string.IsNullOrEmpty(date) && DateOnly.TryParse(date, out var parsedDate))
            {
                query = query.Where(b => b.BookingDate == parsedDate);
            }

            if (!string.IsNullOrEmpty(status))
            {
                if (status == "refund")
                {
                    query = query.Where(b => b.PaymentStatus == PaymentStatus.RefundPending);
                }
                else if (status == "overdue")
                {
                    query = OverdueUnpaid(query);
                }
                else if (status == "noshow")
                {
                    query = query.Where(b => b.NoShowAt != null);
                }
                else if (Enum.TryParse<BookingStatus>(status, true, out var bookingStatus))
                {
                    query = query.Where(b => b.Status == bookingStatus);
                }
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = q.Trim();
                int.TryParse(kw.Replace("#", "").Replace("BK-", "", StringComparison.OrdinalIgnoreCase), out var idKw);
                var codeKw = TicketCode.Normalize(kw) ?? "";
                var groupKw = kw.ToUpperInvariant();
                query = query.Where(b => b.Id == idKw
                    || (b.CustomerName != null && b.CustomerName.Contains(kw))
                    || (b.CustomerPhone != null && b.CustomerPhone.Contains(kw))
                    || (codeKw != "" && b.CheckInCode == codeKw)
                    || (b.GroupCode != null && b.GroupCode == groupKw));
            }

            return query;
        }

        // 6b. Xuất danh sách đơn đặt sân (theo bộ lọc hiện tại) ra file CSV mở được bằng Excel — chỉ Chủ sân
        [HttpGet]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> ExportBookings(int? facilityId, string? status, string? date, string? q)
        {
            var facilityIds = await ManagedFacilities().Select(f => f.Id).ToListAsync();
            var bookings = await FilterBookings(facilityIds, facilityId, status, date, q)
                .OrderByDescending(b => b.BookingDate)
                .ThenByDescending(b => b.StartTime)
                .Take(10000)
                .ToListAsync();

            static string Csv(string? v)
            {
                v ??= string.Empty;
                // Chặn công thức Excel (CSV injection) và escape dấu nháy
                if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
                return "\"" + v.Replace("\"", "\"\"") + "\"";
            }
            static string PayText(PaymentStatus s) => s switch
            {
                PaymentStatus.Unpaid => "Chưa thanh toán",
                PaymentStatus.Paid => "Đã thanh toán",
                PaymentStatus.RefundPending => "Chờ hoàn tiền",
                PaymentStatus.Refunded => "Đã hoàn tiền",
                _ => s.ToString()
            };

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Mã đơn,Cụm sân,Sân,Ngày chơi,Giờ bắt đầu,Giờ kết thúc,Khách hàng,Số điện thoại,Email,Tổng tiền (VNĐ),Trạng thái,Thanh toán,Phương thức,Khách không đến,Ngày tạo");
            foreach (var b in bookings)
            {
                sb.AppendJoin(',', new[]
                {
                    Csv($"BK-{b.Id}"),
                    Csv(b.Court?.Facility?.Name),
                    Csv(b.Court?.Name),
                    Csv(b.BookingDate.ToString("dd/MM/yyyy")),
                    Csv(BookingRules.Hm(b.StartTime)),
                    Csv(BookingRules.Hm(b.EndTime)),
                    Csv(b.CustomerName ?? b.Customer?.FullName),
                    Csv(b.CustomerPhone ?? b.Customer?.PhoneNumber),
                    Csv(b.Customer?.Email),
                    b.TotalAmount.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
                    Csv(BookingRules.StatusText(b.Status)),
                    Csv(PayText(b.PaymentStatus)),
                    Csv(b.PaymentMethod),
                    Csv(b.NoShowAt != null ? "Có" : ""),
                    Csv(VnTime.FromUtc(b.CreatedAt).ToString("dd/MM/yyyy HH:mm"))
                });
                sb.AppendLine();
            }

            // BOM UTF-8 để Excel hiển thị đúng tiếng Việt
            var bytes = System.Text.Encoding.UTF8.GetPreamble()
                .Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return File(bytes, "text/csv; charset=utf-8", $"don-dat-san-{VnTime.Now:yyyyMMdd-HHmm}.csv");
        }

        // 7. Cập nhật trạng thái đơn đặt sân (Duyệt / Xác nhận thanh toán tiền mặt / Hủy)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateBookingStatus(int bookingId, BookingStatus status, PaymentStatus? paymentStatus, [FromServices] IPaymentService payments, string? returnAction = "Bookings", int? facilityId = null, string? date = null)
        {
            var booking = await _unitOfWork.Bookings.Query().FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || !await CanManageCourtAsync(booking.CourtId)) return DenyAccess();

            if (status == BookingStatus.Cancelled && booking.Status != BookingStatus.Cancelled)
            {
                // Chủ sân / Quản lý sân hủy: hoàn 100% tự động vào ví khách (đơn trả bằng ví)
                var cancel = await payments.CancelBookingAsync(bookingId, GetCurrentUserId(), null);
                TempData[cancel.Success ? "SuccessMessage" : "ErrorMessage"] = cancel.Message;
            }
            else
            {
                var result = await _bookingService.UpdateBookingStatusAsync(bookingId, status, paymentStatus, GetCurrentUserId());
                TempData[result.IsSuccess ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            }

            if (returnAction == "ScheduleBoard" && facilityId.HasValue)
            {
                return RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId = facilityId.Value, date });
            }

            // Quay lại đúng trang danh sách đang xem (giữ bộ lọc / phân trang)
            var referer = Request.Headers.Referer.ToString();
            if (!string.IsNullOrEmpty(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var refUri)
                && Url.IsLocalUrl(refUri.PathAndQuery) && refUri.Host == Request.Host.Host)
            {
                return LocalRedirect(refUri.PathAndQuery);
            }

            return RedirectToAction(nameof(Bookings));
        }

        /// <summary>Ghi nhận khách không đến: đơn đã trả tiền thì giữ tiền, đơn chưa trả tiền thì hủy để nhả sân.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkNoShow(int bookingId, string? returnAction = null, int? facilityId = null, string? date = null)
        {
            var booking = await _unitOfWork.Bookings.Query().AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || !await CanManageCourtAsync(booking.CourtId)) return DenyAccess();

            var result = await _bookingService.MarkNoShowAsync(bookingId, GetCurrentUserId());
            TempData[result.IsSuccess ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            return returnAction == "ScheduleBoard" && facilityId.HasValue
                ? RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId = facilityId.Value, date })
                : BackToReferer(nameof(Bookings));
        }

        /// <summary>Bỏ ghi nhận "khách không đến" khi bấm nhầm: khôi phục đơn về trạng thái trước đó.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UndoNoShow(int bookingId, string? returnAction = null, int? facilityId = null, string? date = null)
        {
            var booking = await _unitOfWork.Bookings.Query().AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || !await CanManageCourtAsync(booking.CourtId)) return DenyAccess();

            var result = await _bookingService.UndoNoShowAsync(bookingId, GetCurrentUserId());
            TempData[result.IsSuccess ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            return returnAction == "ScheduleBoard" && facilityId.HasValue
                ? RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId = facilityId.Value, date })
                : BackToReferer(nameof(Bookings));
        }

        /// <summary>Lịch sử thao tác của một đơn (ai thu tiền, hủy, soát vé...), nạp vào hộp thoại ở danh sách đơn.</summary>
        [HttpGet]
        public async Task<IActionResult> BookingHistory(int bookingId)
        {
            var booking = await _unitOfWork.Bookings.Query().AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || !await CanManageCourtAsync(booking.CourtId)) return NotFound();

            var logs = await _unitOfWork.Context.BookingLogs.AsNoTracking()
                .Where(l => l.BookingId == bookingId)
                .OrderByDescending(l => l.Id)
                .ToListAsync();
            ViewBag.Booking = booking;
            return PartialView("_BookingHistory", logs);
        }

        // 7b. Đặt sân nhanh tại quầy (Dành cho khách vãng lai hoặc đặt trực tiếp qua điện thoại)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> QuickBookCourt(int facilityId, int courtId, string date, string? startTime, string? endTime, string? customerName, string? customerPhone, decimal? totalAmount, bool isPaid, List<int>? courtIds = null, string? priceReason = null)
        {
            if (!DateOnly.TryParse(date, out var bookingDate))
            {
                TempData["ErrorMessage"] = "Ngày đặt sân không hợp lệ.";
                return RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId, date });
            }
            if (!TryParseRange(startTime, endTime, out var start, out var end))
            {
                TempData["ErrorMessage"] = "Giờ đặt sân không hợp lệ.";
                return RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId, date });
            }

            if (!await CanManageFacilityAsync(facilityId)) return DenyAccess();

            // Đặt nhiều sân con cùng khung giờ: danh sách courtIds (ô tích chọn); không có thì dùng courtId như cũ
            var selectedIds = (courtIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
            if (selectedIds.Count == 0 && courtId > 0) selectedIds.Add(courtId);
            if (selectedIds.Count == 0)
            {
                TempData["ErrorMessage"] = "Vui lòng chọn ít nhất một sân.";
                return RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId, date });
            }

            var courts = await _unitOfWork.Courts.Query().Where(c => selectedIds.Contains(c.Id)).ToListAsync();
            if (courts.Count != selectedIds.Count || courts.Any(c => c.FacilityId != facilityId))
            {
                TempData["ErrorMessage"] = "Sân con không hợp lệ.";
                return RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId, date });
            }

            // Đơn tại quầy được ghi dưới tài khoản người đang thao tác (chủ sân / admin)
            // Dùng chung luồng tạo đơn với khách online: kiểm tra giờ hợp lệ, giờ mở cửa,
            // sân đang hoạt động, lịch bảo trì và chống trùng lịch trong Serializable Transaction.
            // Để trống / 0 ở ô giá riêng => hệ thống tự tính theo bảng giá khung giờ của từng sân.
            var items = selectedIds.Select(id => new BookingDto
            {
                CourtId = id,
                CustomerId = GetCurrentUserId(),
                CustomerName = string.IsNullOrWhiteSpace(customerName) ? "Khách vãng lai" : customerName.Trim(),
                CustomerPhone = customerPhone?.Trim(),
                BookingDate = bookingDate,
                StartTime = start,
                EndTime = end
            }).ToList();

            var result = items.Count == 1
                ? await _bookingService.CreateCounterBookingAsync(items[0], totalAmount, isPaid, GetCurrentUserId(), priceReason)
                : await _bookingService.CreateCounterGroupBookingAsync(items, totalAmount, isPaid, GetCurrentUserId(), priceReason);

            if (!result.IsSuccess)
            {
                TempData["ErrorMessage"] = result.Message;
                return RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId, date });
            }

            var names = string.Join(", ", result.Bookings.Select(b => courts.First(c => c.Id == b.CourtId).Name));
            TempData["SuccessMessage"] = $"Đặt sân nhanh thành công tại {names} ({BookingRules.Hm(start)} - {BookingRules.Hm(end)}), tổng tiền {result.Bookings.Sum(b => b.TotalAmount):N0} đ! "
                + string.Join(", ", result.Bookings.Select(b => $"#BK-{b.Id}"));
            return RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId, date });
        }

        // 7c. Chuyển đơn sang sân con khác trong cùng cụm (giữ nguyên ngày giờ, mã vé; sân mới rẻ hơn thì hoàn chênh lệch)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TransferBooking(int bookingId, int targetCourtId, string? reason, string? returnAction = null, int? facilityId = null, string? date = null)
        {
            var booking = await _unitOfWork.Bookings.Query().AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || !await CanManageCourtAsync(booking.CourtId) || !await CanManageCourtAsync(targetCourtId)) return DenyAccess();

            var result = await _courtOps.TransferBookingAsync(bookingId, targetCourtId, reason, GetCurrentUserId());
            TempData[result.IsSuccess ? "SuccessMessage" : "ErrorMessage"] = result.Message;

            if (returnAction == "ScheduleBoard" && facilityId.HasValue)
            {
                return RedirectToAction(nameof(CourtController.ScheduleBoard), new { facilityId = facilityId.Value, date });
            }
            if (returnAction == "Maintenance" && facilityId.HasValue)
            {
                return RedirectToAction(nameof(MaintenanceController.Maintenance), new { facilityId = facilityId.Value });
            }

            var referer = Request.Headers.Referer.ToString();
            if (!string.IsNullOrEmpty(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var refUri)
                && Url.IsLocalUrl(refUri.PathAndQuery) && refUri.Host == Request.Host.Host)
            {
                return LocalRedirect(refUri.PathAndQuery);
            }
            return RedirectToAction(nameof(Bookings));
        }

        /// <summary>Các sân con còn trống để chuyển đơn tới (gọi bằng AJAX từ danh sách đơn).</summary>
        [HttpGet]
        public async Task<IActionResult> TransferTargets(int bookingId)
        {
            var booking = await _unitOfWork.Bookings.Query().AsNoTracking()
                .Include(b => b.Court)
                .FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking?.Court == null || !await CanManageCourtAsync(booking.CourtId)) return NotFound();

            var free = await _courtOps.GetFreeCourtsAsync(booking.Court.FacilityId, booking);
            return Json(free.OrderByDescending(c => CourtTypes.Same(c.CourtType, booking.Court.CourtType)).Select(c => new
            {
                id = c.Id,
                name = $"{c.Name} · {c.CourtType}" + (CourtTypes.Same(c.CourtType, booking.Court.CourtType) ? "" : " (khác loại)")
            }));
        }

        // ===== Soát vé tại sân: quét QR hoặc nhập mã vé =====
        [HttpGet]
        public async Task<IActionResult> CheckIn(string? code)
        {
            var facilityIds = await ManagedFacilities().Select(f => f.Id).ToListAsync();
            var today = DateOnly.FromDateTime(VnTime.Now);

            ViewBag.Code = code;
            if (!string.IsNullOrWhiteSpace(code))
            {
                var normalized = TicketCode.Normalize(code);
                Booking? booking = null;
                if (normalized != null)
                {
                    booking = await _unitOfWork.Bookings.Query()
                        .Include(b => b.Court).ThenInclude(c => c!.Facility)
                        .Include(b => b.Customer)
                        .Include(b => b.ServiceDetails).ThenInclude(d => d.FacilityService)
                        .FirstOrDefaultAsync(b => b.CheckInCode == normalized
                                                  && b.Court != null && facilityIds.Contains(b.Court.FacilityId));
                }
                ViewBag.Booking = booking;
                ViewBag.NotFound = booking == null;
                ViewBag.BadFormat = normalized == null;
                // Vừa bấm "Xác nhận check-in" xong → hiện "Check-in thành công" thay vì cảnh báo "đã check-in trước đó".
                // TempData chỉ đọc được 1 lần nên tải lại trang / quét lại vé sau đó vẫn cảnh báo vé đã dùng.
                ViewBag.JustCheckedIn = booking != null
                                        && int.TryParse(TempData["JustCheckedIn"]?.ToString(), out var justId)
                                        && justId == booking.Id;
            }

            ViewBag.TodayCheckIns = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .Where(b => b.Court != null && facilityIds.Contains(b.Court.FacilityId)
                            && b.BookingDate == today && b.CheckedInAt != null)
                .OrderByDescending(b => b.CheckedInAt)
                .Take(30)
                .ToListAsync();
            ViewBag.TodayExpected = await _unitOfWork.Bookings.Query()
                .CountAsync(b => b.Court != null && facilityIds.Contains(b.Court.FacilityId)
                                 && b.BookingDate == today && b.Status != BookingStatus.Cancelled);
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmCheckIn(int bookingId)
        {
            var booking = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court)
                .FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || booking.Court == null || !await CanManageFacilityAsync(booking.Court.FacilityId)) return DenyAccess();

            var block = BookingRules.GetCheckInBlockReason(booking, VnTime.Now);
            if (block != null)
            {
                TempData["ErrorMessage"] = block;
            }
            else
            {
                bool wasNoShow = booking.NoShowAt != null;
                booking.CheckedInAt = DateTime.UtcNow;
                booking.CheckedInBy = GetCurrentUserId();
                booking.NoShowAt = null; // khách tới muộn sau khi đã ghi nhận "không đến"
                // Khách vào sân với đơn chưa trả tiền: chốt đơn thành "trả tại sân" để không bị coi là giữ chỗ quá hạn
                // và hiện trong mục đơn quá giờ chưa thu tiền
                if (booking.Status == BookingStatus.Pending && booking.PaymentStatus == PaymentStatus.Unpaid)
                    booking.Status = BookingStatus.Confirmed;
                await BookingAudit.AddAsync(_unitOfWork.Context, booking.Id, booking.CheckedInBy, BookingLogAction.CheckedIn,
                    wasNoShow ? "Khách đến muộn, bỏ ghi nhận không đến" : null);
                try
                {
                    await _unitOfWork.CompleteAsync();
                    TempData["JustCheckedIn"] = booking.Id;
                    TempData["SuccessMessage"] = $"Đã check-in vé #BK-{booking.Id} · {booking.CustomerName ?? "Khách"} · {booking.Court.Name} · {booking.BookingDate:dd/MM/yyyy} {BookingRules.Hm(booking.StartTime)}–{BookingRules.Hm(booking.EndTime)}.";
                }
                catch (DbUpdateConcurrencyException)
                {
                    TempData["ErrorMessage"] = "Vé vừa được cập nhật ở nơi khác. Vui lòng quét lại.";
                }
            }
            return RedirectToAction(nameof(CheckIn), new { code = booking.CheckInCode });
        }
    }
}
