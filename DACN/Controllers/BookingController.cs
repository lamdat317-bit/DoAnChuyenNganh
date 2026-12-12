using System;
using System.Security.Claims;
using System.Threading.Tasks;
using DACN.Models.DTOs;
using DACN.Models.Enums;
using DACN.Repositories;
using DACN.Models;
using DACN.Models.ViewModels;
using DACN.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace DACN.Controllers
{
    public class BookingController : Controller
    {
        private readonly IBookingService _bookingService;
        private readonly IFacilityService _facilityService;
        private readonly IUnitOfWork _unitOfWork;
        private readonly INotificationService _notifications;

        public BookingController(
            IBookingService bookingService,
            IFacilityService facilityService,
            IUnitOfWork unitOfWork,
            INotificationService notifications)
        {
            _bookingService = bookingService;
            _facilityService = facilityService;
            _unitOfWork = unitOfWork;
            _notifications = notifications;
        }

        private string CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

        /// <summary>Cụm sân đang ẩn (chưa duyệt / bị từ chối) chỉ Chủ sân và Quản lý sân phụ trách xem được.</summary>
        private async Task<bool> CanViewFacilityAsync(Facility? facility)
            => facility != null && (facility.ApprovalStatus == FacilityApprovalStatus.Approved
                || await IsStaffOfFacilityAsync(facility.Id));

        /// <summary>Chủ sân (mọi cụm sân) hoặc Quản lý sân được giao cụm sân này.</summary>
        private async Task<bool> IsStaffOfFacilityAsync(int facilityId)
        {
            if (User.IsInRole(AppRoles.Owner)) return true;
            if (!User.IsInRole(AppRoles.Manager)) return false;
            var userId = CurrentUserId;
            return await _unitOfWork.Context.FacilityStaffs.AnyAsync(s => s.FacilityId == facilityId && s.UserId == userId);
        }

        /// <summary>
        /// Chỉ khách đặt đơn, Chủ sân, hoặc Quản lý sân phụ trách cụm sân chứa đơn mới được xem / thanh toán đơn.
        /// </summary>
        private async Task<bool> CanAccessBookingAsync(int bookingId)
        {
            if (User.IsInRole(AppRoles.Owner)) return true;
            var userId = CurrentUserId;
            var isManager = User.IsInRole(AppRoles.Manager);
            return await _unitOfWork.Bookings.Query().AnyAsync(b => b.Id == bookingId
                && (b.CustomerId == userId
                    || (isManager && b.Court != null && b.Court.Facility != null && b.Court.Facility.Staff.Any(s => s.UserId == userId))));
        }

        // Trả ảnh biên lai từ SQL — chỉ người đặt, chủ sân hoặc Admin xem được
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> ProofImage(int bookingId)
        {
            if (!await CanAccessBookingAsync(bookingId)) return Forbid();
            var proof = await _unitOfWork.PaymentProofs.FirstOrDefaultAsync(p => p.BookingId == bookingId);
            if (proof == null) return NotFound();
            Response.Headers.CacheControl = "private, max-age=86400";
            // Ảnh SVG do người dùng gửi: chặn script nếu ai đó mở trực tiếp link ảnh
            Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:";
            Response.Headers.XContentTypeOptions = "nosniff";
            return File(proof.Data, proof.ContentType);
        }

        // 1. Tìm kiếm sân theo môn thể thao, từ khóa địa điểm, tỉnh thành và sắp xếp
        public async Task<IActionResult> Index(int? sportTypeId, string? keyword, int? cityId, string? sortBy,
            decimal? minPrice, decimal? maxPrice, int page = 1, string? sport = null)
        {
            const int pageSize = 12;

            // Cho phép lọc theo tên môn (vd ?sport=tennis) — dùng cho link ở footer / chia sẻ
            if (!sportTypeId.HasValue && !string.IsNullOrWhiteSpace(sport))
            {
                var s = sport.Trim().ToLower();
                var match = (await _unitOfWork.SportTypes.GetAllAsync())
                    .FirstOrDefault(t => t.Name.ToLower().Contains(s));
                sportTypeId = match?.Id;
            }
            var facilities = await _facilityService.SearchFacilitiesAsync(sportTypeId, keyword, cityId, sortBy);

            // Lọc theo khoảng giá (theo giá thấp nhất của cụm sân)
            if (minPrice.HasValue && minPrice.Value > 0) facilities = facilities.Where(f => f.MinPrice >= minPrice.Value).ToList();
            if (maxPrice.HasValue && maxPrice.Value > 0) facilities = facilities.Where(f => f.MinPrice <= maxPrice.Value).ToList();

            var sportTypes = await _unitOfWork.SportTypes.GetAllAsync();
            var cities = await _unitOfWork.CityProvinces.GetAllAsync();

            var totalCount = facilities.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            page = Math.Clamp(page, 1, totalPages);

            ViewBag.SportTypes = new SelectList(sportTypes, "Id", "Name", sportTypeId);
            ViewBag.SportTypeList = sportTypes.ToList();
            ViewBag.Cities = new SelectList(cities, "Id", "Name", cityId);
            ViewBag.Keyword = keyword;
            ViewBag.SelectedSportTypeId = sportTypeId;
            ViewBag.SelectedCityId = cityId;
            ViewBag.SelectedSortBy = sortBy;
            ViewBag.MinPrice = minPrice;
            ViewBag.MaxPrice = maxPrice;
            ViewBag.Page = page;
            ViewBag.TotalPages = totalPages;
            ViewBag.TotalCount = totalCount;

            // Dữ liệu cho chế độ xem bản đồ: toàn bộ kết quả lọc có tọa độ GPS
            ViewBag.MapData = facilities
                .Where(f => FacilityMap.HasCoordinates(f.Latitude, f.Longitude))
                .Select(f => new
                {
                    id = f.Id,
                    name = f.Name,
                    addr = f.Address,
                    sport = f.SportTypeName,
                    price = f.MinPrice,
                    rating = f.ReviewCount > 0 ? f.AverageRating : (double?)null,
                    lat = f.Latitude!.Value,
                    lng = f.Longitude!.Value,
                    courtId = f.FirstCourtId
                })
                .ToList();

            return View(facilities.Skip((page - 1) * pageSize).Take(pageSize).ToList());
        }

        // ===== Sân yêu thích =====

        /// <summary>Danh sách Id cụm sân mà người dùng đã lưu (để tô trái tim trên thẻ sân).</summary>
        [HttpGet]
        public async Task<IActionResult> FavoriteIds()
        {
            if (User.Identity?.IsAuthenticated != true) return Json(Array.Empty<int>());
            var uid = CurrentUserId;
            var ids = await _unitOfWork.Context.FavoriteFacilities
                .Where(f => f.UserId == uid)
                .Select(f => f.FacilityId)
                .ToListAsync();
            return Json(ids);
        }

        /// <summary>Thêm / bỏ cụm sân khỏi danh sách yêu thích (gọi bằng AJAX).</summary>
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleFavorite(int facilityId)
        {
            var uid = CurrentUserId;
            var facility = await _unitOfWork.Facilities.Query().FirstOrDefaultAsync(f => f.Id == facilityId);
            if (!await CanViewFacilityAsync(facility)) return NotFound();

            var db = _unitOfWork.Context;
            var existing = await db.FavoriteFacilities.FirstOrDefaultAsync(f => f.UserId == uid && f.FacilityId == facilityId);
            bool isFavorite;
            if (existing != null)
            {
                db.FavoriteFacilities.Remove(existing);
                isFavorite = false;
            }
            else
            {
                db.FavoriteFacilities.Add(new FavoriteFacility { UserId = uid, FacilityId = facilityId });
                isFavorite = true;
            }
            await db.SaveChangesAsync();
            var count = await db.FavoriteFacilities.CountAsync(f => f.UserId == uid);
            return Json(new { isFavorite, count });
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Favorites()
        {
            var uid = CurrentUserId;
            var ids = await _unitOfWork.Context.FavoriteFacilities
                .Where(f => f.UserId == uid)
                .OrderByDescending(f => f.CreatedAt)
                .Select(f => f.FacilityId)
                .ToListAsync();
            var all = await _facilityService.SearchFacilitiesAsync(null, null);
            var model = ids.Select(id => all.FirstOrDefault(f => f.Id == id))
                .Where(f => f != null)
                .Select(f => f!)
                .ToList();
            return View(model);
        }

        // 2. Xem ma trận lịch trống thời gian thực của 1 sân trong ngày
        [HttpGet]
        public async Task<IActionResult> Matrix(int courtId, string? date)
        {
            DateOnly selectedDate;
            if (!string.IsNullOrEmpty(date) && DateOnly.TryParse(date, out var parsedDate))
            {
                selectedDate = parsedDate;
            }
            else
            {
                selectedDate = DateOnly.FromDateTime(DateTime.Today);
            }

            try
            {
                var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!string.IsNullOrEmpty(currentUserId))
                {
                    var currentUser = await _unitOfWork.Context.Users.FindAsync(currentUserId);
                    ViewBag.CurrentUserFullName = currentUser?.FullName;
                    ViewBag.CurrentUserPhone = currentUser?.PhoneNumber;
                }

                var facilityOfCourt = await _unitOfWork.Courts.Query().Where(c => c.Id == courtId).Select(c => c.Facility).FirstOrDefaultAsync();
                if (!await CanViewFacilityAsync(facilityOfCourt))
                {
                    TempData["ErrorMessage"] = "Sân không tồn tại hoặc chưa được duyệt.";
                    return RedirectToAction(nameof(Index));
                }

                // Chủ cụm sân không đặt online ở sân của mình: trang chỉ dẫn sang Đặt tại quầy
                ViewBag.IsFacilityOwner = !string.IsNullOrEmpty(currentUserId) && facilityOfCourt?.OwnerId == currentUserId;

                var matrixViewModel = await _bookingService.GetCourtScheduleMatrixAsync(courtId, selectedDate);
                return View(matrixViewModel);
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        // 3. Đặt sân - Xử lý Race Condition / Concurrency
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(BookingDto dto, string? bookingDate, string? startTime, string? endTime)
        {
            // Fallback parse nếu model binder không nhận chuỗi trực tiếp (vd "24:00" cho sân mở tới nửa đêm)
            if (dto.BookingDate == default && !string.IsNullOrEmpty(bookingDate) && DateOnly.TryParse(bookingDate, out var pDate))
            {
                dto.BookingDate = pDate;
            }
            var rawStart = Request.Form["StartTime"].FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? startTime;
            var rawEnd = Request.Form["EndTime"].FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? endTime;
            bool hasTimes = BookingRules.TryParseHm(rawStart, out var pStart) & BookingRules.TryParseHm(rawEnd, out var pEnd);
            if (hasTimes)
            {
                dto.StartTime = pStart;
                dto.EndTime = pEnd;
            }

            // Đơn luôn thuộc về tài khoản đang đăng nhập (không tin CustomerId gửi lên từ form)
            dto.CustomerId = CurrentUserId;

            // Gán hoặc chuẩn hóa Họ tên & SĐT người đặt sân
            if (string.IsNullOrWhiteSpace(dto.CustomerName))
            {
                var userObj = await _unitOfWork.Context.Users.FindAsync(dto.CustomerId);
                dto.CustomerName = userObj?.FullName ?? "Khách đặt sân";
            }
            if (string.IsNullOrWhiteSpace(dto.CustomerPhone))
            {
                var userObj = await _unitOfWork.Context.Users.FindAsync(dto.CustomerId);
                dto.CustomerPhone = userObj?.PhoneNumber ?? "Chưa cung cấp";
            }

            if (dto.BookingDate == default)
            {
                dto.BookingDate = DateOnly.FromDateTime(DateTime.Today);
            }

            // Đặt nhiều sân con 1 lần: mỗi sân gửi lên 1 bộ (itemCourtId, itemStart, itemEnd)
            var itemCourtIds = Request.Form["itemCourtId"];
            var itemStarts = Request.Form["itemStart"];
            var itemEnds = Request.Form["itemEnd"];
            var items = new List<BookingDto>();
            if (itemCourtIds.Count > 0)
            {
                if (itemStarts.Count != itemCourtIds.Count || itemEnds.Count != itemCourtIds.Count)
                {
                    TempData["ErrorMessage"] = "Dữ liệu chọn sân không hợp lệ. Vui lòng chọn lại.";
                    return RedirectToAction(nameof(Matrix), new { courtId = dto.CourtId, date = dto.BookingDate.ToString("yyyy-MM-dd") });
                }
                for (int i = 0; i < itemCourtIds.Count; i++)
                {
                    if (!int.TryParse(itemCourtIds[i], out var cid) || cid <= 0
                        || !BookingRules.TryParseHm(itemStarts[i], out var s) || !BookingRules.TryParseHm(itemEnds[i], out var e) || s >= e)
                    {
                        TempData["ErrorMessage"] = "Khung giờ đã chọn không hợp lệ. Vui lòng chọn lại.";
                        return RedirectToAction(nameof(Matrix), new { courtId = dto.CourtId, date = dto.BookingDate.ToString("yyyy-MM-dd") });
                    }
                    items.Add(new BookingDto
                    {
                        CourtId = cid,
                        CustomerId = dto.CustomerId,
                        CustomerName = dto.CustomerName,
                        CustomerPhone = dto.CustomerPhone,
                        BookingDate = dto.BookingDate,
                        StartTime = s,
                        EndTime = e,
                        Note = dto.Note,
                        SelectedServiceIds = dto.SelectedServiceIds,
                        ServiceQuantities = dto.ServiceQuantities
                    });
                }
                if (dto.CourtId <= 0) dto.CourtId = items[0].CourtId;
            }
            else
            {
                // Form cũ: 1 sân (CourtId + StartTime + EndTime)
                if (dto.CourtId <= 0)
                {
                    TempData["ErrorMessage"] = "Vui lòng chọn sân thi đấu hợp lệ.";
                    return RedirectToAction(nameof(Index));
                }

                if (!hasTimes || dto.StartTime >= dto.EndTime)
                {
                    TempData["ErrorMessage"] = "Vui lòng nhấp chọn một khung giờ trống trước khi bấm Giữ Chỗ.";
                    return RedirectToAction(nameof(Matrix), new { courtId = dto.CourtId, date = dto.BookingDate.ToString("yyyy-MM-dd") });
                }
                items.Add(dto);
            }

            var result = items.Count == 1
                ? await _bookingService.CreateBookingAsync(items[0])
                : await _bookingService.CreateGroupBookingAsync(items);

            if (!result.IsSuccess)
            {
                TempData["ErrorMessage"] = result.Message;
                return RedirectToAction(nameof(Matrix), new { courtId = dto.CourtId, date = dto.BookingDate.ToString("yyyy-MM-dd") });
            }

            TempData["SuccessMessage"] = result.Message;
            return RedirectToAction(nameof(Checkout), new { bookingId = result.BookingId });
        }

        // 4. Màn hình thanh toán đơn đặt sân
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Checkout(int bookingId, [FromServices] IBankService bank, [FromServices] IPaymentService payments)
        {
            if (!await CanAccessBookingAsync(bookingId)) return Forbid();
            var booking = await _bookingService.GetBookingByIdAsync(bookingId);
            if (booking == null)
            {
                return NotFound("Đơn đặt sân không tồn tại.");
            }

            // Đơn đã thanh toán thì chuyển thẳng sang vé xác nhận
            if (booking.PaymentStatus != PaymentStatus.Unpaid)
            {
                return RedirectToAction(nameof(Confirmation), new { bookingId });
            }

            // Đơn đã hủy / đã hoàn thành / quá hạn giữ chỗ (sẽ bị hủy ngay) / đã tới giờ chơi thì không thanh toán online nữa
            var check = await _bookingService.CheckPayableAsync(bookingId);
            if (!check.IsSuccess)
            {
                TempData["ErrorMessage"] = check.Message;
                // Đơn vẫn còn hiệu lực (trả tại quầy): về trang vé; đơn đã hủy: về lịch sân để đặt lại
                if (check.Booking != null && check.Booking.Status != BookingStatus.Cancelled)
                    return RedirectToAction(nameof(Confirmation), new { bookingId });
                return RedirectToAction(nameof(Matrix), new { courtId = booking.CourtId, date = booking.BookingDate.ToString("yyyy-MM-dd") });
            }

            // Ví của người xem (chỉ khách đặt đơn mới thanh toán được)
            ViewBag.Wallet = await bank.EnsureAccountAsync(CurrentUserId);
            ViewBag.IsOwnBooking = booking.CustomerId == CurrentUserId && !booking.IsCounterBooking;
            // Đơn đặt nhiều sân: thanh toán chung 1 lần cho các đơn cùng nhóm còn chờ thanh toán
            ViewBag.GroupBookings = await payments.GetPayableGroupAsync(booking, booking.CustomerId);
            return View(booking);
        }

        // 5a. Thanh toán bằng ví - bước 1: xin mã OTP (giả lập: hiện trên màn hình + in ra console)
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RequestPaymentOtp(int bookingId, [FromServices] IPaymentService payments)
        {
            var result = await payments.RequestPaymentOtpAsync(bookingId, CurrentUserId);
            if (result.Success)
            {
                TempData["PaymentOtp"] = result.Otp;
                TempData["PaymentOtpExpires"] = result.OtpExpiresAtUtc!.Value.ToString("o");
                TempData["SuccessMessage"] = result.Message;
            }
            else
            {
                TempData["ErrorMessage"] = result.Message;
                if (result.InsufficientFunds) TempData["PaymentShortfall"] = result.Shortfall.ToString();
            }
            return RedirectToAction(nameof(Checkout), new { bookingId });
        }

        // 5b. Thanh toán bằng ví - bước 2: nhập OTP → trừ ví khách, cộng ví chủ sân, đơn chuyển sang ĐÃ THANH TOÁN
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmPayment(int bookingId, string? otp, [FromServices] IPaymentService payments)
        {
            var result = await payments.ConfirmPaymentAsync(bookingId, CurrentUserId, otp);
            if (result.Success)
            {
                TempData["SuccessMessage"] = result.Message;
                return RedirectToAction(nameof(Confirmation), new { bookingId });
            }
            TempData["ErrorMessage"] = result.Message;
            if (result.InsufficientFunds) TempData["PaymentShortfall"] = result.Shortfall.ToString();
            return RedirectToAction(nameof(Checkout), new { bookingId });
        }

        // Xem trước số tiền được hoàn nếu hủy ngay (popup xác nhận hủy gọi bằng AJAX)
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> CancelPreview(int bookingId, [FromServices] IPaymentService payments)
        {
            var p = await payments.PreviewCancelAsync(bookingId, CurrentUserId);
            return Json(new
            {
                canCancel = p.CanCancel,
                blockReason = p.BlockReason,
                isPaid = p.IsPaid,
                percent = p.RefundPercent,
                paid = p.PaidAmount,
                refund = p.RefundAmount,
                paidText = Money.Vnd(p.PaidAmount),
                refundText = Money.Vnd(p.RefundAmount),
                movedServicesText = p.MovedServices > 0 ? Money.Vnd(p.MovedServices) : null
            });
        }

        // 5d. Cổng Sao Kê / Quản Lý Ngân Hàng Ảo (Chỉ dành riêng cho Chủ sân)
        [HttpGet]
        public IActionResult VirtualBankLedger()
        {
            return RedirectToAction("Index", "Bank", new { area = "Admin" });
        }

        // 6. Xác nhận đặt sân thành công
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Confirmation(int bookingId)
        {
            if (!await CanAccessBookingAsync(bookingId)) return Forbid();
            var booking = await _bookingService.GetBookingByIdAsync(bookingId);
            if (booking == null)
            {
                return NotFound();
            }

            ViewBag.ExistingMatchPostId = await _unitOfWork.MatchPosts.Query()
                .Where(p => p.BookingId == booking.Id && p.Status != MatchPostStatus.Cancelled)
                .Select(p => (int?)p.Id)
                .FirstOrDefaultAsync();

            // Các vé khác trong cùng lần đặt nhiều sân
            ViewBag.GroupSiblings = string.IsNullOrEmpty(booking.GroupCode)
                ? new List<Booking>()
                : await _unitOfWork.Bookings.Query().AsNoTracking()
                    .Include(b => b.Court)
                    .Where(b => b.GroupCode == booking.GroupCode && b.CustomerId == booking.CustomerId && b.Id != booking.Id)
                    .OrderBy(b => b.Id)
                    .ToListAsync();

            return View(booking);
        }

        // 7. Lịch sử đặt sân & Quản lý vé sân của khách hàng
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> MyBookings(string? filter = "all")
        {
            var userId = CurrentUserId;
            var allBookings = await _bookingService.GetCustomerBookingsAsync(userId);

            // Những đơn đã được đánh giá (để ẩn nút "Đánh giá"), kể cả đánh giá đã bị chủ sân gỡ (không được đánh giá lại)
            var bookingIds = allBookings.Select(b => b.Id).ToList();
            var reviewed = await _unitOfWork.Reviews.Query().IgnoreQueryFilters()
                .Where(r => bookingIds.Contains(r.BookingId))
                .Select(r => new { r.BookingId, Removed = r.DeletedAt != null })
                .ToListAsync();
            ViewBag.ReviewedBookingIds = reviewed.Select(r => r.BookingId).ToHashSet();
            ViewBag.RemovedReviewBookingIds = reviewed.Where(r => r.Removed).Select(r => r.BookingId).ToHashSet();

            // Đơn nào đã có kèo (mỗi đơn chỉ 1 kèo) → hiện nút "Xem kèo" thay vì "Tạo kèo"
            ViewBag.MatchPostByBooking = (await _unitOfWork.MatchPosts.Query()
                .Where(p => p.BookingId != null && bookingIds.Contains(p.BookingId.Value) && p.Status != MatchPostStatus.Cancelled)
                .Select(p => new { BookingId = p.BookingId!.Value, p.Id })
                .ToListAsync())
                .GroupBy(x => x.BookingId)
                .ToDictionary(g => g.Key, g => g.First().Id);

            var today = DateOnly.FromDateTime(DateTime.Today);

            var filteredBookings = filter?.ToLower() switch
            {
                "upcoming" => allBookings.Where(b => b.BookingDate >= today && b.Status != Models.Enums.BookingStatus.Cancelled).ToList(),
                "completed" => allBookings.Where(b => (b.BookingDate < today || b.Status == Models.Enums.BookingStatus.Completed) && b.Status != Models.Enums.BookingStatus.Cancelled).ToList(),
                "unpaid" => allBookings.Where(b => b.PaymentStatus == Models.Enums.PaymentStatus.Unpaid && b.Status != Models.Enums.BookingStatus.Cancelled).ToList(),
                "cancelled" => allBookings.Where(b => b.Status == Models.Enums.BookingStatus.Cancelled).ToList(),
                _ => allBookings
            };

            ViewBag.ActiveFilter = filter?.ToLower() ?? "all";
            ViewBag.TotalCount = allBookings.Count;
            ViewBag.UpcomingCount = allBookings.Count(b => b.BookingDate >= today && b.Status != Models.Enums.BookingStatus.Cancelled);
            ViewBag.CompletedCount = allBookings.Count(b => (b.BookingDate < today || b.Status == Models.Enums.BookingStatus.Completed) && b.Status != Models.Enums.BookingStatus.Cancelled);
            ViewBag.UnpaidCount = allBookings.Count(b => b.PaymentStatus == Models.Enums.PaymentStatus.Unpaid && b.Status != Models.Enums.BookingStatus.Cancelled);
            ViewBag.CancelledCount = allBookings.Count(b => b.Status == Models.Enums.BookingStatus.Cancelled);

            return View(filteredBookings);
        }

        // 8. Hủy đơn đặt sân
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int bookingId, string? reason, [FromServices] IPaymentService payments)
        {
            // Hủy + hoàn tiền tự động vào ví theo chính sách (PaymentService kiểm tra quyền: chỉ đơn của chính mình)
            var result = await payments.CancelBookingAsync(bookingId, CurrentUserId, reason);

            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;

            return RedirectToAction(nameof(MyBookings));
        }

        // 8b. Khách hàng đánh giá cụm sân sau khi đã chơi xong (mỗi đơn 1 lần)
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitReview(ReviewFormViewModel model)
        {
            var userId = CurrentUserId;
            var booking = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .FirstOrDefaultAsync(b => b.Id == model.BookingId && b.CustomerId == userId && !b.IsCounterBooking);

            if (booking == null || booking.Court == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy đơn đặt sân của bạn.";
                return RedirectToAction(nameof(MyBookings));
            }

            // Chủ sân / Quản lý sân không được tự đánh giá cụm sân mình vận hành
            if (booking.Court.Facility != null && (booking.Court.Facility.OwnerId == userId || await IsStaffOfFacilityAsync(booking.Court.FacilityId)))
            {
                TempData["ErrorMessage"] = "Bạn đang vận hành cụm sân này nên không thể tự đánh giá.";
                return RedirectToAction(nameof(MyBookings));
            }

            if (!DACN.Services.BookingRules.CanReview(booking, DateTime.Now))
            {
                var endsAt = DACN.Services.BookingRules.EndsAt(booking);
                TempData["ErrorMessage"] = endsAt > DateTime.Now && booking.Status != BookingStatus.Cancelled
                    ? $"Chưa kết thúc giờ chơi. Bạn có thể đánh giá sau {endsAt:HH:mm} ngày {endsAt:dd/MM/yyyy}."
                    : "Bạn chỉ có thể đánh giá sau khi đã thanh toán và kết thúc giờ chơi.";
                return RedirectToAction(nameof(MyBookings));
            }

            if (model.Rating < 1 || model.Rating > 5)
            {
                TempData["ErrorMessage"] = "Vui lòng chọn từ 1 đến 5 sao.";
                return RedirectToAction(nameof(MyBookings));
            }

            // Tìm cả đánh giá đã bị gỡ: đánh giá bị chủ sân gỡ thì không được đăng lại cho đơn này
            var existing = await _unitOfWork.Reviews.Query().IgnoreQueryFilters()
                .Where(r => r.BookingId == booking.Id)
                .Select(r => new { Removed = r.DeletedAt != null })
                .FirstOrDefaultAsync();
            if (existing != null)
            {
                TempData["ErrorMessage"] = existing.Removed
                    ? "Đánh giá của đơn này đã bị chủ sân gỡ nên không thể đánh giá lại."
                    : "Đơn đặt sân này đã được đánh giá rồi.";
                return RedirectToAction(nameof(MyBookings));
            }

            var comment = model.Comment?.Trim();
            if (comment?.Length > 1000) comment = comment[..1000];

            await _unitOfWork.Reviews.AddAsync(new Review
            {
                BookingId = booking.Id,
                FacilityId = booking.Court.FacilityId,
                CustomerId = userId,
                Rating = model.Rating,
                Comment = string.IsNullOrWhiteSpace(comment) ? null : comment,
                CreatedAt = DateTime.UtcNow
            });
            try
            {
                await _unitOfWork.CompleteAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
            {
                // Bấm gửi nhiều lần cùng lúc: chỉ mục duy nhất theo đơn giữ lại đúng 1 đánh giá
                _unitOfWork.Context.ChangeTracker.Clear();
                TempData["ErrorMessage"] = "Đơn đặt sân này đã được đánh giá rồi.";
                return RedirectToAction(nameof(MyBookings));
            }

            await _notifications.NotifyFacilityOwnerAsync(booking.Court.FacilityId,
                $"Đánh giá mới {model.Rating}★ cho {booking.Court.Facility?.Name}",
                string.IsNullOrWhiteSpace(comment) ? $"{booking.CustomerName} chấm {model.Rating} sao." : $"{booking.CustomerName}: \"{(comment.Length > 140 ? comment[..140] + "…" : comment)}\"",
                $"/Owner/Facility/Reviews?facilityId={booking.Court.FacilityId}", "bi-star-fill", model.Rating <= 3 ? "amber" : "green");

            TempData["SuccessMessage"] = "Cảm ơn bạn đã đánh giá! Nhận xét của bạn đã được đăng lên trang cụm sân.";
            return RedirectToAction(nameof(FacilityDetail), new { id = booking.Court.FacilityId });
        }

        // 9. Chi tiết cụm sân thể thao (Giới thiệu, sân con, bảng giá, dịch vụ tiện ích)
        [HttpGet]
        public async Task<IActionResult> FacilityDetail(int id)
        {
            var facility = await _facilityService.GetFacilityDetailAsync(id);
            if (facility != null && !await CanViewFacilityAsync(facility)) facility = null;
            if (facility == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy cụm sân được yêu cầu.";
                return RedirectToAction(nameof(Index));
            }

            // Danh sách ảnh thật của sân (chỉ lấy Id, ảnh bìa lên đầu)
            ViewBag.PhotoIds = await _unitOfWork.Context.FacilityImages
                .Where(i => i.FacilityId == facility.Id)
                .OrderByDescending(i => i.IsCover).ThenBy(i => i.SortOrder).ThenBy(i => i.Id)
                .Select(i => i.Id)
                .ToListAsync();

            // Sân con đang bảo trì ngay lúc này (hiện nhãn trên thẻ sân)
            var courtIds = facility.Courts.Select(c => c.Id).ToList();
            var nowLocal = DateTime.Now;
            ViewBag.MaintenanceNow = (await _unitOfWork.Context.CourtMaintenances.AsNoTracking()
                    .Where(m => courtIds.Contains(m.CourtId) && m.StartAt <= nowLocal && m.EndAt > nowLocal)
                    .ToListAsync())
                .GroupBy(m => m.CourtId)
                .ToDictionary(g => g.Key, g => g.First());

            await TrackRecentViewAsync(facility.Id);
            return View(facility);
        }

        // ===== Sân đã xem gần đây (theo tài khoản) =====
        private const int RecentViewsKept = 8;

        /// <summary>Ghi nhận tài khoản vừa xem cụm sân; chỉ giữ <see cref="RecentViewsKept"/> sân mới nhất.</summary>
        private async Task TrackRecentViewAsync(int facilityId)
        {
            if (User.Identity?.IsAuthenticated != true) return;
            var uid = CurrentUserId;
            var db = _unitOfWork.Context;
            try
            {
                var row = await db.RecentlyViewedFacilities.FirstOrDefaultAsync(r => r.UserId == uid && r.FacilityId == facilityId);
                if (row != null) row.ViewedAt = DateTime.UtcNow;
                else db.RecentlyViewedFacilities.Add(new RecentlyViewedFacility { UserId = uid, FacilityId = facilityId });
                await db.SaveChangesAsync();

                var old = await db.RecentlyViewedFacilities.Where(r => r.UserId == uid)
                    .OrderByDescending(r => r.ViewedAt).Skip(RecentViewsKept).ToListAsync();
                if (old.Count > 0)
                {
                    db.RecentlyViewedFacilities.RemoveRange(old);
                    await db.SaveChangesAsync();
                }
            }
            catch (DbUpdateException)
            {
                // Mở 2 tab cùng lúc có thể trùng khóa (UserId, FacilityId): bỏ qua, lịch sử xem không quan trọng tới mức chặn trang
                db.ChangeTracker.Clear();
            }
        }

        /// <summary>Danh sách sân tài khoản đã xem gần đây (trang chủ gọi bằng AJAX).</summary>
        [HttpGet]
        public async Task<IActionResult> RecentViews()
        {
            if (User.Identity?.IsAuthenticated != true) return Json(Array.Empty<object>());
            var uid = CurrentUserId;
            var db = _unitOfWork.Context;
            var rows = await db.RecentlyViewedFacilities
                .Where(r => r.UserId == uid && r.Facility != null && r.Facility.ApprovalStatus == FacilityApprovalStatus.Approved)
                .OrderByDescending(r => r.ViewedAt)
                .Take(RecentViewsKept)
                .Select(r => new
                {
                    r.FacilityId,
                    r.Facility!.Name,
                    Sport = r.Facility.SportType != null ? r.Facility.SportType.Name : null,
                    MinPrice = r.Facility.Courts.SelectMany(c => c.TimeSlots).Select(s => (decimal?)s.Price).Min(),
                    CoverId = db.FacilityImages.Where(i => i.FacilityId == r.FacilityId)
                        .OrderByDescending(i => i.IsCover).ThenBy(i => i.SortOrder).ThenBy(i => i.Id)
                        .Select(i => (int?)i.Id).FirstOrDefault()
                })
                .ToListAsync();

            return Json(rows.Select(r => new
            {
                id = r.FacilityId.ToString(),
                name = r.Name,
                sport = r.Sport ?? "Thể thao",
                price = (r.MinPrice ?? BookingRules.DefaultPricePerHour).ToString("N0"),
                img = r.CoverId.HasValue ? DACN.Services.FacilityService.PhotoUrl(r.CoverId.Value) : DACN.Services.FacilityService.GetSportCoverImage(r.Sport, r.FacilityId)
            }));
        }

        /// <summary>Xóa lịch sử sân đã xem của tài khoản.</summary>
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ClearRecentViews()
        {
            var uid = CurrentUserId;
            await _unitOfWork.Context.RecentlyViewedFacilities.Where(r => r.UserId == uid).ExecuteDeleteAsync();
            return Json(new { ok = true });
        }

        /// <summary>Ảnh cụm sân lưu trong SQL. Cụm sân đang ẩn thì chỉ Chủ sân / Quản lý sân phụ trách xem được.</summary>
        [HttpGet("Booking/FacilityImage/{id:int}")]
        public async Task<IActionResult> FacilityImage(int id)
        {
            var meta = await _unitOfWork.Context.FacilityImages
                .Where(i => i.Id == id)
                .Select(i => new { i.Facility!.ApprovalStatus, i.FacilityId })
                .FirstOrDefaultAsync();
            if (meta == null) return NotFound();

            bool isPublic = meta.ApprovalStatus == FacilityApprovalStatus.Approved;
            if (!isPublic && !await IsStaffOfFacilityAsync(meta.FacilityId)) return NotFound();

            var img = await _unitOfWork.Context.FacilityImages
                .Where(i => i.Id == id)
                .Select(i => new { i.Data, i.ContentType })
                .FirstAsync();

            // Mỗi ảnh có Id riêng và không bị sửa nội dung → cho trình duyệt cache lâu
            Response.Headers.CacheControl = isPublic ? "public, max-age=604800, immutable" : "private, max-age=3600";
            Response.Headers.XContentTypeOptions = "nosniff";
            return File(img.Data, img.ContentType);
        }
    }
}
