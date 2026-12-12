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
    /// <summary>
    /// Khu vận hành sân. Quản lý sân chỉ thấy các cụm sân được giao; Chủ sân thấy tất cả.
    /// Các chức năng chỉ Chủ sân được dùng được đánh dấu [Authorize(Roles = AppRoles.Owner)]:
    /// tạo / sửa / xóa cụm sân, thống kê doanh thu, xuất Excel, hoàn tiền, cấu hình thông báo, giao quản lý.
    /// </summary>
    [Area("Owner")]
    [Authorize(Roles = AppRoles.Staff)]
    public class FacilityController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IBookingService _bookingService;
        private readonly IFacilityService _facilityService;
        private readonly INotificationService _notifications;
        private readonly ICourtOperationsService _courtOps;

        public FacilityController(
            IUnitOfWork unitOfWork,
            IBookingService bookingService,
            IFacilityService facilityService,
            INotificationService notifications,
            ICourtOperationsService courtOps)
        {
            _unitOfWork = unitOfWork;
            _bookingService = bookingService;
            _facilityService = facilityService;
            _notifications = notifications;
            _courtOps = courtOps;
        }

        private string GetCurrentUserId()
        {
            return User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        }

        private bool IsOwner => User.IsInRole(AppRoles.Owner);

        /// <summary>Đơn giá sân / dịch vụ tối đa: đủ cho mọi sân thật, chặn nhập nhầm thừa số 0.</summary>
        private const decimal MaxPrice = 100_000_000m;

        private string CurrentUserName() => User.FindFirstValue("FullName") is { Length: > 0 } n ? n : (User.Identity?.Name ?? "Quản lý sân");

        /// <summary>Quay về trang gửi yêu cầu (vd trang Duyệt cụm sân của Hệ thống), mặc định trang Cụm sân.</summary>
        private IActionResult BackTo(string? returnUrl)
            => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(Index));

        /// <summary>Các cụm sân mà người dùng hiện tại được phép vận hành (Chủ sân: tất cả, Quản lý sân: cụm được giao).</summary>
        private IQueryable<Facility> ManagedFacilities()
            => _unitOfWork.Facilities.Query().OperableBy(GetCurrentUserId(), IsOwner ? UserRole.Owner : UserRole.FacilityManager);

        private Task<bool> CanManageFacilityAsync(int facilityId)
            => ManagedFacilities().AnyAsync(f => f.Id == facilityId);

        private Task<bool> CanManageCourtAsync(int courtId)
            => ManagedFacilities().AnyAsync(f => f.Courts.Any(c => c.Id == courtId));

        private IActionResult DenyAccess()
        {
            TempData["ErrorMessage"] = "Bạn không có quyền quản lý cụm sân / sân con này.";
            return RedirectToAction(nameof(Index));
        }

        /// <summary>
        /// Môn thể thao / tỉnh thành gửi lên từ form phải có thật trong danh mục
        /// (form bị sửa tay thì báo lỗi trên form thay vì lỗi khóa ngoại 500 khi lưu).
        /// </summary>
        private async Task ValidateLookupIdsAsync(int sportTypeId, int? cityId)
        {
            if (!await _unitOfWork.SportTypes.AnyAsync(s => s.Id == sportTypeId))
                ModelState.AddModelError(nameof(CreateFacilityViewModel.SportTypeId), "Vui lòng chọn môn thể thao hợp lệ.");
            if (cityId.HasValue && !await _unitOfWork.CityProvinces.AnyAsync(c => c.Id == cityId.Value))
                ModelState.AddModelError(nameof(CreateFacilityViewModel.CityId), "Vui lòng chọn tỉnh / thành phố hợp lệ.");
        }

        // 1. Danh sách cụm sân của Owner
        public async Task<IActionResult> Index()
        {
            var facilities = await ManagedFacilities()
                .Include(f => f.SportType)
                .Include(f => f.Courts)
                    .ThenInclude(c => c.TimeSlots)
                .Include(f => f.Services)
                // Cụm sân đang chờ duyệt (thêm mới / xóa) lên đầu để không bị bỏ sót
                .OrderByDescending(f => f.DeletionRequestedAt != null)
                .ThenByDescending(f => f.ApprovalStatus == FacilityApprovalStatus.Pending)
                .ThenBy(f => f.Id)
                .ToListAsync();

            var facilityIds = facilities.Select(f => f.Id).ToList();
            var courtIds = facilities.SelectMany(f => f.Courts).Select(c => c.Id).ToList();

            // Tên người gửi yêu cầu xóa cụm sân
            var requesterIds = facilities.Where(f => f.DeletionRequestedById != null).Select(f => f.DeletionRequestedById!).Distinct().ToList();
            ViewBag.RequesterNames = requesterIds.Count == 0
                ? new Dictionary<string, string>()
                : await _unitOfWork.Context.Users.AsNoTracking()
                    .Where(u => requesterIds.Contains(u.Id))
                    .ToDictionaryAsync(u => u.Id, u => u.FullName);

            var today = DateOnly.FromDateTime(DateTime.Today);
            var todayBookings = await _unitOfWork.Bookings.Query()
                .Where(b => courtIds.Contains(b.CourtId) && b.BookingDate == today)
                .ToListAsync();

            ViewBag.TotalFacilities = facilities.Count;
            ViewBag.TotalCourts = courtIds.Count;
            ViewBag.TodayBookingsCount = todayBookings.Count(b => b.Status != BookingStatus.Cancelled);
            if (IsOwner) // doanh thu chỉ Chủ sân được xem
                ViewBag.TodayRevenue = todayBookings.Sum(BookingRules.RevenueOf);

            // Lịch bảo trì đang diễn ra / sắp tới của từng sân con (hiện nhãn trên thẻ sân)
            var now = DateTime.Now;
            // Sân con dùng chung mặt sân (vd sân 7 ghép từ 2 sân 5)
            ViewBag.SharedCourts = new SharedCourtMap(await _unitOfWork.Context.CourtLinks.AsNoTracking()
                .Where(l => courtIds.Contains(l.CourtId)).ToListAsync());
            ViewBag.MaintenanceByCourt = (await _unitOfWork.Context.CourtMaintenances.AsNoTracking()
                    .Where(m => courtIds.Contains(m.CourtId) && m.EndAt > now)
                    .OrderBy(m => m.StartAt)
                    .ToListAsync())
                .GroupBy(m => m.CourtId)
                .ToDictionary(g => g.Key, g => g.First());

            // Quản lý sân phụ trách từng cụm sân (Chủ sân xem và giao / bỏ giao)
            var db = _unitOfWork.Context;
            ViewBag.StaffByFacility = (await db.FacilityStaffs.AsNoTracking()
                    .Where(s => facilityIds.Contains(s.FacilityId))
                    .Select(s => new StaffItem(s.FacilityId, s.UserId, s.User!.FullName, s.User.Email ?? ""))
                    .ToListAsync())
                .GroupBy(s => s.FacilityId)
                .ToDictionary(g => g.Key, g => g.OrderBy(s => s.FullName).ToList());
            if (IsOwner)
            {
                var now2 = DateTimeOffset.UtcNow;
                ViewBag.ManagerAccounts = await db.Users.AsNoTracking()
                    .Where(u => u.Role == UserRole.FacilityManager && (u.LockoutEnd == null || u.LockoutEnd < now2))
                    .OrderBy(u => u.FullName)
                    .Select(u => new StaffItem(0, u.Id, u.FullName, u.Email ?? ""))
                    .ToListAsync();
            }

            return View(facilities);
        }

        public record StaffItem(int FacilityId, string UserId, string FullName, string Email);

        // 1b. Chủ sân giao / bỏ giao Quản lý sân phụ trách cụm sân
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> AssignManager(int facilityId, string userId)
        {
            var db = _unitOfWork.Context;
            var facility = await db.Facilities.AsNoTracking().Where(f => f.Id == facilityId).Select(f => new { f.Id, f.Name }).FirstOrDefaultAsync();
            var manager = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Id, u.FullName, u.Role }).FirstOrDefaultAsync();
            if (facility == null || manager == null || manager.Role != UserRole.FacilityManager)
            {
                TempData["ErrorMessage"] = "Cụm sân hoặc tài khoản Quản lý sân không hợp lệ.";
                return RedirectToAction(nameof(Index));
            }

            if (await db.FacilityStaffs.AnyAsync(s => s.FacilityId == facilityId && s.UserId == userId))
            {
                TempData["ErrorMessage"] = $"{manager.FullName} đã phụ trách {facility.Name}.";
                return RedirectToAction(nameof(Index));
            }

            db.FacilityStaffs.Add(new FacilityStaff { FacilityId = facilityId, UserId = userId, AssignedAt = DateTime.UtcNow });
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Bấm 2 lần cùng lúc: khóa chính (FacilityId, UserId) chặn bản ghi trùng
                db.ChangeTracker.Clear();
                TempData["ErrorMessage"] = $"{manager.FullName} đã phụ trách {facility.Name}.";
                return RedirectToAction(nameof(Index));
            }

            await _notifications.NotifyUserAsync(userId, $"Bạn được giao quản lý {facility.Name}",
                "Chủ sân vừa giao cho bạn phụ trách cụm sân này: bảng lịch, đơn đặt sân, soát vé, bảo trì và bảng giá.",
                "/Owner/Facility/Index", "bi-person-badge", "blue");
            TempData["SuccessMessage"] = $"Đã giao {manager.FullName} quản lý {facility.Name}.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> UnassignManager(int facilityId, string userId)
        {
            var db = _unitOfWork.Context;
            var removed = await db.FacilityStaffs.Where(s => s.FacilityId == facilityId && s.UserId == userId).ExecuteDeleteAsync();
            if (removed > 0)
            {
                var name = await db.Users.Where(u => u.Id == userId).Select(u => u.FullName).FirstOrDefaultAsync();
                var facilityName = await db.Facilities.Where(f => f.Id == facilityId).Select(f => f.Name).FirstOrDefaultAsync();
                TempData["SuccessMessage"] = $"Đã thôi giao {name} quản lý {facilityName}.";
            }
            return RedirectToAction(nameof(Index));
        }

        // 2. Timeline Schedule Board - Ma trận lịch đặt sân theo thời gian thực của toàn bộ sân con
        public async Task<IActionResult> ScheduleBoard(int facilityId, string? date)
        {
            // Không truyền facilityId (link từ menu) => mở cụm sân đầu tiên mà người dùng quản lý
            if (facilityId <= 0)
            {
                facilityId = await ManagedFacilities().OrderBy(f => f.Id).Select(f => f.Id).FirstOrDefaultAsync();
                if (facilityId == 0)
                {
                    TempData["ErrorMessage"] = "Bạn chưa có cụm sân nào. Hãy tạo cụm sân trước khi xem bảng lịch.";
                    return RedirectToAction(nameof(CreateFacility));
                }
            }
            else if (!await CanManageFacilityAsync(facilityId))
            {
                return DenyAccess();
            }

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
                var scheduleModel = await _bookingService.GetFacilityTimelineScheduleAsync(facilityId, selectedDate);
                ViewBag.AllFacilities = await ManagedFacilities()
                    .Select(f => new Facility { Id = f.Id, Name = f.Name, Address = f.Address })
                    .ToListAsync();
                ViewBag.SelectedDate = selectedDate.ToString("yyyy-MM-dd");
                ViewBag.PrevDate = selectedDate.AddDays(-1).ToString("yyyy-MM-dd");
                ViewBag.NextDate = selectedDate.AddDays(1).ToString("yyyy-MM-dd");
                ViewBag.TodayDate = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");
                return View(scheduleModel);
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        // 3. Thêm Sân Con Mới vào Cụm Sân
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddCourt(int facilityId, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                TempData["ErrorMessage"] = "Tên sân không được để trống.";
                return RedirectToAction(nameof(Index));
            }
            name = name.Trim();
            if (name.Length > 100)
            {
                TempData["ErrorMessage"] = "Tên sân tối đa 100 ký tự.";
                return RedirectToAction(nameof(Index));
            }

            var facility = await ManagedFacilities().FirstOrDefaultAsync(f => f.Id == facilityId);
            if (facility == null)
            {
                return DenyAccess();
            }

            var court = new Court
            {
                FacilityId = facilityId,
                Name = name,
                IsActive = true
            };

            await _unitOfWork.Courts.AddAsync(court);
            await _unitOfWork.CompleteAsync();

            // Tự động thêm khung giờ mặc định cho sân con (sân mở qua đêm: 2 khung)
            foreach (var slot in TimeSlotPlanner.DefaultSlots(court.Id, facility))
            {
                await _unitOfWork.TimeSlots.AddAsync(slot);
            }
            await _unitOfWork.CompleteAsync();

            TempData["SuccessMessage"] = $"Thêm sân con \"{name}\" thành công với khung giờ hoạt động mặc định!";
            return RedirectToAction(nameof(Index));
        }

        // 4. Bật / Tắt trạng thái hoạt động của sân con (Active / Maintenance)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleCourtStatus(int courtId)
        {
            if (!await CanManageCourtAsync(courtId)) return DenyAccess();
            var court = await _unitOfWork.Courts.GetByIdAsync(courtId);
            if (court == null)
            {
                TempData["ErrorMessage"] = "Sân không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            court.IsActive = !court.IsActive;
            _unitOfWork.Courts.Update(court);
            await _unitOfWork.CompleteAsync();

            TempData["SuccessMessage"] = $"Đã chuyển trạng thái sân \"{court.Name}\" sang: [{(court.IsActive ? "Đang hoạt động" : "Tạm ngưng / Bảo trì")}].";

            // Tạm ngưng chỉ chặn đơn mới: các đơn đã đặt vẫn còn hiệu lực nên phải nhắc xử lý, không thì khách tới mà sân đóng
            if (!court.IsActive)
            {
                var upcoming = await _courtOps.GetAffectedBookingsAsync(courtId, DateTime.Now, DateTime.Now.AddYears(1), includeShared: false);
                if (upcoming.Count > 0)
                {
                    var sample = string.Join(", ", upcoming.Take(5).Select(b => $"#BK-{b.Id} ({b.BookingDate:dd/MM} {BookingRules.Hm(b.StartTime)})"));
                    TempData["WarningMessage"] = $"Sân \"{court.Name}\" vẫn còn {upcoming.Count} đơn sắp tới chưa xử lý: {sample}{(upcoming.Count > 5 ? "…" : "")}. Hãy chuyển sang sân khác hoặc hủy các đơn này ở trang Đơn đặt sân để khách không tới mà sân đang đóng.";
                }
            }
            return RedirectToAction(nameof(Index));
        }

        /// <summary>Khai báo các sân con dùng chung mặt sân với sân này (vd sân 7 người ghép từ 2 sân 5 người).</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveSharedCourts(int courtId, List<int>? sharedCourtIds)
        {
            if (!await CanManageCourtAsync(courtId)) return DenyAccess();

            var result = await _courtOps.SetSharedCourtsAsync(courtId, sharedCourtIds ?? new List<int>());
            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            if (result.Conflicts.Count > 0)
            {
                var sample = string.Join(", ", result.Conflicts.Take(5).Select(x =>
                    $"#BK-{x.A.Id} ({x.A.Court?.Name}) và #BK-{x.B.Id} ({x.B.Court?.Name}) ngày {x.A.BookingDate:dd/MM} {BookingRules.Hm(x.A.StartTime)}"));
                TempData["WarningMessage"] = $"Có {result.Conflicts.Count} cặp đơn đã đặt trước đó đang trùng giờ trên cùng mặt sân: {sample}{(result.Conflicts.Count > 5 ? "…" : "")}. Hãy chuyển sân hoặc hủy bớt ở trang Đơn đặt sân.";
            }
            return RedirectToAction(nameof(Index));
        }

        // 5. Quản lý khung giờ & Bảng giá của Sân con (TimeSlots)
        public async Task<IActionResult> ManageTimeSlots(int courtId)
        {
            if (!await CanManageCourtAsync(courtId)) return DenyAccess();
            var court = await _unitOfWork.Courts.Query()
                .Include(c => c.Facility)
                .Include(c => c.TimeSlots)
                .FirstOrDefaultAsync(c => c.Id == courtId);

            if (court == null)
            {
                return NotFound("Không tìm thấy sân yêu cầu.");
            }

            return View(court);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddTimeSlot(int courtId, string? startTime, string? endTime, decimal price, bool isPeakHour)
        {
            if (!await CanManageCourtAsync(courtId)) return DenyAccess();
            if (!TryParseRange(startTime, endTime, out var start, out var end))
            {
                TempData["ErrorMessage"] = "Giờ bắt đầu / kết thúc không hợp lệ.";
                return RedirectToAction(nameof(ManageTimeSlots), new { courtId });
            }
            return await AddTimeSlotCore(courtId, start, end, price, isPeakHour);
        }

        /// <summary>
        /// Đọc khoảng giờ từ ô nhập giờ của trình duyệt. Ô type="time" không nhập được 24:00,
        /// nên giờ kết thúc 00:00 (khi giờ bắt đầu khác 00:00) được hiểu là nửa đêm cuối ngày.
        /// </summary>
        private static bool TryParseRange(string? startText, string? endText, out TimeSpan start, out TimeSpan end)
        {
            end = default;
            if (!BookingRules.TryParseHm(startText, out start) || !BookingRules.TryParseHm(endText, out end)) return false;
            if (end == TimeSpan.Zero && start > TimeSpan.Zero) end = BookingRules.EndOfDay;
            return true;
        }

        private async Task<IActionResult> AddTimeSlotCore(int courtId, TimeSpan startTime, TimeSpan endTime, decimal price, bool isPeakHour)
        {
            if (startTime >= endTime)
            {
                TempData["ErrorMessage"] = "Giờ bắt đầu phải nhỏ hơn giờ kết thúc.";
                return RedirectToAction(nameof(ManageTimeSlots), new { courtId });
            }

            // Giá 0đ tạo ra đơn không thanh toán qua ví được (số tiền giao dịch phải lớn hơn 0)
            if (price is <= 0 or > MaxPrice)
            {
                TempData["ErrorMessage"] = $"Đơn giá mỗi giờ phải lớn hơn 0đ và tối đa {MaxPrice:N0}đ.";
                return RedirectToAction(nameof(ManageTimeSlots), new { courtId });
            }

            var court = await _unitOfWork.Courts.Query()
                .Include(c => c.Facility)
                .Include(c => c.TimeSlots)
                .FirstOrDefaultAsync(c => c.Id == courtId);

            if (court == null)
            {
                TempData["ErrorMessage"] = "Sân không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            if (court.Facility != null && !BookingRules.IsWithinOpenHours(court.Facility, startTime, endTime))
            {
                TempData["ErrorMessage"] = $"Khung giờ phải nằm trong giờ hoạt động của cụm sân ({BookingRules.OpenHoursText(court.Facility)}). Sân mở qua đêm: nhập riêng khung trước và sau 24:00.";
                return RedirectToAction(nameof(ManageTimeSlots), new { courtId });
            }

            // Khung giờ mới được ưu tiên: các khung cũ bị chồng lấn sẽ được cắt bớt / tách đôi / xóa,
            // để mỗi thời điểm chỉ thuộc đúng 1 khung giá (tránh tính tiền 2 lần).
            int adjustedCount = 0;
            foreach (var old in court.TimeSlots.Where(s => s.StartTime < endTime && s.EndTime > startTime).ToList())
            {
                adjustedCount++;
                bool keepsLeft = old.StartTime < startTime;
                bool keepsRight = old.EndTime > endTime;

                if (keepsLeft && keepsRight)
                {
                    // Khung cũ bao trùm khung mới => tách làm 2 phần trái / phải
                    await _unitOfWork.TimeSlots.AddAsync(new TimeSlot
                    {
                        CourtId = courtId,
                        StartTime = endTime,
                        EndTime = old.EndTime,
                        Price = old.Price,
                        IsPeakHour = old.IsPeakHour
                    });
                    old.EndTime = startTime;
                }
                else if (keepsLeft)
                {
                    old.EndTime = startTime;
                }
                else if (keepsRight)
                {
                    old.StartTime = endTime;
                }
                else
                {
                    // Khung cũ nằm trọn trong khung mới => bỏ
                    _unitOfWork.TimeSlots.Remove(old);
                }
            }

            await _unitOfWork.TimeSlots.AddAsync(new TimeSlot
            {
                CourtId = courtId,
                StartTime = startTime,
                EndTime = endTime,
                Price = price,
                IsPeakHour = isPeakHour
            });
            await _unitOfWork.CompleteAsync();

            TempData["SuccessMessage"] = adjustedCount > 0
                ? $"Thêm khung giờ và bảng giá thành công! Đã tự động điều chỉnh {adjustedCount} khung giờ cũ bị chồng lấn."
                : "Thêm khung giờ và bảng giá thành công!";
            return RedirectToAction(nameof(ManageTimeSlots), new { courtId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteTimeSlot(int slotId, int courtId)
        {
            var slot = await _unitOfWork.TimeSlots.GetByIdAsync(slotId);
            if (slot != null && !await CanManageCourtAsync(slot.CourtId)) return DenyAccess();
            if (slot != null)
            {
                _unitOfWork.TimeSlots.Remove(slot);
                await _unitOfWork.CompleteAsync();
                TempData["SuccessMessage"] = "Đã xóa khung giờ thành công!";
            }

            return RedirectToAction(nameof(ManageTimeSlots), new { courtId });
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
            ViewBag.VerifyCount = await scope.CountAsync(b => b.PaymentStatus == PaymentStatus.AwaitingVerification && b.Status != BookingStatus.Cancelled);
            ViewBag.RefundCount = await scope.CountAsync(b => b.PaymentStatus == PaymentStatus.RefundPending);
            ViewBag.OverdueCount = await OverdueUnpaid(scope).CountAsync();

            var totalCount = await query.CountAsync();
            // Doanh thu thực: đơn đã trả còn hiệu lực + phần tiền giữ lại của đơn hủy chỉ hoàn một phần (khớp BookingRules.RevenueOf)
            ViewBag.TotalAmount = await query.SumAsync(b => (decimal?)(
                b.PaymentStatus == PaymentStatus.Paid ? (b.Status != BookingStatus.Cancelled ? b.TotalAmount : b.TotalAmount - (b.RefundAmount ?? 0m))
                : (b.PaymentStatus == PaymentStatus.RefundPending || b.PaymentStatus == PaymentStatus.Refunded) && b.RefundAmount != null && b.TotalAmount > b.RefundAmount ? b.TotalAmount - b.RefundAmount.Value
                : 0m)) ?? 0;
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
            var now = DateTime.Now;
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
                if (status == "verify")
                {
                    query = query.Where(b => b.PaymentStatus == PaymentStatus.AwaitingVerification && b.Status != BookingStatus.Cancelled);
                }
                else if (status == "refund")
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
                PaymentStatus.AwaitingVerification => "Chờ kiểm tra biên lai",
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
                    Csv(b.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"))
                });
                sb.AppendLine();
            }

            // BOM UTF-8 để Excel hiển thị đúng tiếng Việt
            var bytes = System.Text.Encoding.UTF8.GetPreamble()
                .Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return File(bytes, "text/csv; charset=utf-8", $"don-dat-san-{DateTime.Now:yyyyMMdd-HHmm}.csv");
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
                // Chủ sân / Admin hủy: hoàn 100% tự động vào ví khách (đơn trả bằng ví)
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
                return RedirectToAction(nameof(ScheduleBoard), new { facilityId = facilityId.Value, date });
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
                ? RedirectToAction(nameof(ScheduleBoard), new { facilityId = facilityId.Value, date })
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
                ? RedirectToAction(nameof(ScheduleBoard), new { facilityId = facilityId.Value, date })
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
        public async Task<IActionResult> QuickBookCourt(int facilityId, int courtId, string date, string? startTime, string? endTime, string? customerName, string? customerPhone, decimal? totalAmount, bool isPaid, List<int>? courtIds = null)
        {
            if (!DateOnly.TryParse(date, out var bookingDate))
            {
                TempData["ErrorMessage"] = "Ngày đặt sân không hợp lệ.";
                return RedirectToAction(nameof(ScheduleBoard), new { facilityId, date });
            }
            if (!TryParseRange(startTime, endTime, out var start, out var end))
            {
                TempData["ErrorMessage"] = "Giờ đặt sân không hợp lệ.";
                return RedirectToAction(nameof(ScheduleBoard), new { facilityId, date });
            }

            if (!await CanManageFacilityAsync(facilityId)) return DenyAccess();

            // Đặt nhiều sân con cùng khung giờ: danh sách courtIds (ô tích chọn); không có thì dùng courtId như cũ
            var selectedIds = (courtIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
            if (selectedIds.Count == 0 && courtId > 0) selectedIds.Add(courtId);
            if (selectedIds.Count == 0)
            {
                TempData["ErrorMessage"] = "Vui lòng chọn ít nhất một sân.";
                return RedirectToAction(nameof(ScheduleBoard), new { facilityId, date });
            }

            var courts = await _unitOfWork.Courts.Query().Where(c => selectedIds.Contains(c.Id)).ToListAsync();
            if (courts.Count != selectedIds.Count || courts.Any(c => c.FacilityId != facilityId))
            {
                TempData["ErrorMessage"] = "Sân con không hợp lệ.";
                return RedirectToAction(nameof(ScheduleBoard), new { facilityId, date });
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
                ? await _bookingService.CreateCounterBookingAsync(items[0], totalAmount, isPaid, GetCurrentUserId())
                : await _bookingService.CreateCounterGroupBookingAsync(items, totalAmount, isPaid, GetCurrentUserId());

            if (!result.IsSuccess)
            {
                TempData["ErrorMessage"] = result.Message;
                return RedirectToAction(nameof(ScheduleBoard), new { facilityId, date });
            }

            var names = string.Join(", ", result.Bookings.Select(b => courts.First(c => c.Id == b.CourtId).Name));
            TempData["SuccessMessage"] = $"Đặt sân nhanh thành công tại {names} ({BookingRules.Hm(start)} - {BookingRules.Hm(end)}), tổng tiền {result.Bookings.Sum(b => b.TotalAmount):N0} đ! "
                + string.Join(", ", result.Bookings.Select(b => $"#BK-{b.Id}"));
            return RedirectToAction(nameof(ScheduleBoard), new { facilityId, date });
        }

        // 7c. Chuyển đơn sang sân con khác trong cùng cụm (giữ nguyên ngày giờ, tiền, mã vé)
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
                return RedirectToAction(nameof(ScheduleBoard), new { facilityId = facilityId.Value, date });
            }
            if (returnAction == "Maintenance" && facilityId.HasValue)
            {
                return RedirectToAction(nameof(Maintenance), new { facilityId = facilityId.Value });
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
            return Json(free.Select(c => new { id = c.Id, name = c.Name }));
        }

        // ===== Bảo trì sân con =====

        // Danh sách lịch bảo trì của cụm sân + form tạo lịch mới
        [HttpGet]
        public async Task<IActionResult> Maintenance(int facilityId, int? courtId)
        {
            if (facilityId <= 0)
            {
                facilityId = courtId.HasValue
                    ? await ManagedFacilities().Where(f => f.Courts.Any(c => c.Id == courtId.Value)).Select(f => f.Id).FirstOrDefaultAsync()
                    : await ManagedFacilities().OrderBy(f => f.Id).Select(f => f.Id).FirstOrDefaultAsync();
                if (facilityId == 0)
                {
                    TempData["ErrorMessage"] = "Bạn chưa có cụm sân nào.";
                    return RedirectToAction(nameof(Index));
                }
            }
            else if (!await CanManageFacilityAsync(facilityId))
            {
                return DenyAccess();
            }

            var facility = await _unitOfWork.Facilities.Query()
                .Include(f => f.Courts)
                .FirstAsync(f => f.Id == facilityId);
            var ids = facility.Courts.Select(c => c.Id).ToList();
            var now = DateTime.Now;

            var all = await _unitOfWork.Context.CourtMaintenances.AsNoTracking()
                .Include(m => m.Court)
                .Where(m => ids.Contains(m.CourtId))
                .OrderBy(m => m.StartAt)
                .ToListAsync();
            var current = all.Where(m => m.EndAt > now).ToList();

            // Đơn đang trùng lịch bảo trì (chưa được chuyển / hủy) để chủ sân xử lý ngay trên trang này
            var conflicts = new List<(CourtMaintenance Maintenance, Booking Booking, List<Court> FreeCourts)>();
            foreach (var m in current)
            {
                foreach (var b in await _courtOps.GetAffectedBookingsAsync(m.CourtId, m.StartAt, m.EndAt, includeShared: true))
                {
                    var free = await _courtOps.GetFreeCourtsAsync(facilityId, b);
                    conflicts.Add((m, b, free));
                }
            }

            ViewBag.Facility = facility;
            ViewBag.AllFacilities = await ManagedFacilities().Select(f => new Facility { Id = f.Id, Name = f.Name }).ToListAsync();
            ViewBag.SelectedCourtId = courtId;
            ViewBag.Current = current;
            ViewBag.Past = all.Where(m => m.EndAt <= now).OrderByDescending(m => m.StartAt).Take(10).ToList();
            ViewBag.Conflicts = conflicts;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddMaintenance(int facilityId, int courtId, string? startDate, string? startTime, string? endDate, string? endTime, string? reason, bool autoTransfer = false)
        {
            if (!await CanManageCourtAsync(courtId)) return DenyAccess();

            if (!DateOnly.TryParse(startDate, out var sd) || !DateOnly.TryParse(endDate, out var ed)
                || !BookingRules.TryParseHm(startTime, out var st) || !BookingRules.TryParseHm(endTime, out var et))
            {
                TempData["ErrorMessage"] = "Ngày giờ bảo trì không hợp lệ.";
                return RedirectToAction(nameof(Maintenance), new { facilityId, courtId });
            }

            var result = await _courtOps.AddMaintenanceAsync(courtId, BookingRules.At(sd, st), BookingRules.At(ed, et), reason, autoTransfer, GetCurrentUserId());
            if (!result.Success)
            {
                TempData["ErrorMessage"] = result.Message;
            }
            else if (result.Unresolved.Count > 0)
            {
                TempData["WarningMessage"] = result.Message;
            }
            else
            {
                TempData["SuccessMessage"] = result.Message;
            }
            return RedirectToAction(nameof(Maintenance), new { facilityId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteMaintenance(int maintenanceId, int facilityId)
        {
            var m = await _unitOfWork.Context.CourtMaintenances.AsNoTracking().FirstOrDefaultAsync(x => x.Id == maintenanceId);
            if (m == null || !await CanManageCourtAsync(m.CourtId)) return DenyAccess();

            await _courtOps.DeleteMaintenanceAsync(maintenanceId);
            TempData["SuccessMessage"] = m.EndAt > DateTime.Now && m.StartAt <= DateTime.Now
                ? "Đã kết thúc bảo trì, sân nhận đặt trở lại."
                : "Đã xóa lịch bảo trì.";
            return RedirectToAction(nameof(Maintenance), new { facilityId });
        }

        // ===== Soát vé tại sân: quét QR hoặc nhập mã vé =====
        [HttpGet]
        public async Task<IActionResult> CheckIn(string? code)
        {
            var facilityIds = await ManagedFacilities().Select(f => f.Id).ToListAsync();
            var today = DateOnly.FromDateTime(DateTime.Now);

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

            var block = BookingRules.GetCheckInBlockReason(booking, DateTime.Now);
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

        // ===== Ảnh cụm sân (chủ sân tải ảnh thật lên) =====
        private const int MaxPhotosPerFacility = 12;
        private const long MaxPhotoBytes = 5 * 1024 * 1024;

        /// <summary>Nhận diện định dạng ảnh theo chữ ký file (không tin phần mở rộng / Content-Type do trình duyệt gửi).</summary>
        private static string? DetectImageType(byte[] b)
        {
            if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
            if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
                && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
            return null;
        }

        [HttpGet]
        public async Task<IActionResult> ManagePhotos(int facilityId)
        {
            var facility = await ManagedFacilities().Include(f => f.SportType).FirstOrDefaultAsync(f => f.Id == facilityId);
            if (facility == null) return DenyAccess();

            ViewBag.Photos = await _unitOfWork.Context.FacilityImages
                .Where(i => i.FacilityId == facilityId)
                .OrderByDescending(i => i.IsCover).ThenBy(i => i.SortOrder).ThenBy(i => i.Id)
                .Select(i => new FacilityPhotoItem(i.Id, i.IsCover, i.OriginalFileName, i.Data.Length))
                .ToListAsync();
            ViewBag.MaxPhotos = MaxPhotosPerFacility;
            return View(facility);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(80 * 1024 * 1024)]
        [RequestFormLimits(MultipartBodyLengthLimit = 80 * 1024 * 1024)]
        public async Task<IActionResult> UploadPhotos(int facilityId, List<IFormFile>? files)
        {
            if (!await CanManageFacilityAsync(facilityId)) return DenyAccess();
            var db = _unitOfWork.Context;

            files = (files ?? new()).Where(f => f != null && f.Length > 0).ToList();
            if (files.Count == 0)
            {
                TempData["ErrorMessage"] = "Vui lòng chọn ít nhất 1 ảnh.";
                return RedirectToAction(nameof(ManagePhotos), new { facilityId });
            }

            var existingCount = await db.FacilityImages.CountAsync(i => i.FacilityId == facilityId);
            if (existingCount >= MaxPhotosPerFacility)
            {
                TempData["ErrorMessage"] = $"Mỗi cụm sân tối đa {MaxPhotosPerFacility} ảnh. Hãy xóa bớt ảnh cũ trước.";
                return RedirectToAction(nameof(ManagePhotos), new { facilityId });
            }

            var (added, skipped) = await SavePhotosAsync(facilityId, files);

            if (added > 0) TempData["SuccessMessage"] = $"Đã tải lên {added} ảnh." + (skipped.Count > 0 ? $" Bỏ qua {skipped.Count} file." : "");
            if (skipped.Count > 0) TempData["ErrorMessage"] = "Không tải được: " + string.Join("; ", skipped.Take(5)) + (skipped.Count > 5 ? "…" : "");
            return RedirectToAction(nameof(ManagePhotos), new { facilityId });
        }

        /// <summary>Lưu ảnh tải lên cho cụm sân (kiểm tra số lượng, dung lượng, định dạng). Ảnh đầu tiên thành ảnh bìa nếu chưa có.</summary>
        private async Task<(int Added, List<string> Skipped)> SavePhotosAsync(int facilityId, IEnumerable<IFormFile> files)
        {
            var db = _unitOfWork.Context;
            var existing = await db.FacilityImages.Where(i => i.FacilityId == facilityId)
                .Select(i => new { i.SortOrder, i.IsCover }).ToListAsync();
            int slots = MaxPhotosPerFacility - existing.Count;

            int nextOrder = existing.Count == 0 ? 0 : existing.Max(e => e.SortOrder) + 1;
            bool hasCover = existing.Any(e => e.IsCover);
            int added = 0;
            var skipped = new List<string>();

            foreach (var file in files)
            {
                if (added >= slots) { skipped.Add($"{file.FileName} (vượt quá {MaxPhotosPerFacility} ảnh)"); continue; }
                if (file.Length > MaxPhotoBytes) { skipped.Add($"{file.FileName} (lớn hơn 5MB)"); continue; }

                using var ms = new System.IO.MemoryStream();
                await file.CopyToAsync(ms);
                var bytes = ms.ToArray();
                var type = DetectImageType(bytes);
                if (type == null) { skipped.Add($"{file.FileName} (không phải ảnh JPG/PNG/WebP)"); continue; }

                db.FacilityImages.Add(new FacilityImage
                {
                    FacilityId = facilityId,
                    Data = bytes,
                    ContentType = type,
                    OriginalFileName = System.IO.Path.GetFileName(file.FileName).Length > 200
                        ? System.IO.Path.GetFileName(file.FileName)[..200] : System.IO.Path.GetFileName(file.FileName),
                    SortOrder = nextOrder++,
                    IsCover = !hasCover && added == 0
                });
                added++;
            }
            await db.SaveChangesAsync();
            return (added, skipped);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetCoverPhoto(int photoId)
        {
            var db = _unitOfWork.Context;
            var photo = await db.FacilityImages.Where(i => i.Id == photoId).Select(i => new { i.Id, i.FacilityId }).FirstOrDefaultAsync();
            if (photo == null || !await CanManageFacilityAsync(photo.FacilityId)) return DenyAccess();

            await db.FacilityImages.Where(i => i.FacilityId == photo.FacilityId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsCover, i => i.Id == photo.Id));
            TempData["SuccessMessage"] = "Đã đặt làm ảnh bìa.";
            return RedirectToAction(nameof(ManagePhotos), new { facilityId = photo.FacilityId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MovePhoto(int photoId, int direction)
        {
            var db = _unitOfWork.Context;
            var photo = await db.FacilityImages.Where(i => i.Id == photoId).Select(i => new { i.Id, i.FacilityId }).FirstOrDefaultAsync();
            if (photo == null || !await CanManageFacilityAsync(photo.FacilityId)) return DenyAccess();

            // Đánh lại thứ tự liên tục rồi đổi chỗ với ảnh bên cạnh (không đọc dữ liệu ảnh)
            var order = await db.FacilityImages.Where(i => i.FacilityId == photo.FacilityId)
                .OrderBy(i => i.SortOrder).ThenBy(i => i.Id).Select(i => i.Id).ToListAsync();
            int idx = order.IndexOf(photoId), target = idx + (direction < 0 ? -1 : 1);
            if (idx >= 0 && target >= 0 && target < order.Count)
            {
                (order[idx], order[target]) = (order[target], order[idx]);
                for (int k = 0; k < order.Count; k++)
                {
                    int id = order[k], pos = k;
                    await db.FacilityImages.Where(i => i.Id == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.SortOrder, pos));
                }
            }
            return RedirectToAction(nameof(ManagePhotos), new { facilityId = photo.FacilityId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePhoto(int photoId)
        {
            var db = _unitOfWork.Context;
            var photo = await db.FacilityImages.Where(i => i.Id == photoId).Select(i => new { i.Id, i.FacilityId, i.IsCover }).FirstOrDefaultAsync();
            if (photo == null || !await CanManageFacilityAsync(photo.FacilityId)) return DenyAccess();

            await db.FacilityImages.Where(i => i.Id == photo.Id).ExecuteDeleteAsync();
            if (photo.IsCover)
            {
                // Ảnh bìa bị xóa → ảnh đầu tiên còn lại thành ảnh bìa
                var next = await db.FacilityImages.Where(i => i.FacilityId == photo.FacilityId)
                    .OrderBy(i => i.SortOrder).ThenBy(i => i.Id).Select(i => (int?)i.Id).FirstOrDefaultAsync();
                if (next.HasValue)
                    await db.FacilityImages.Where(i => i.Id == next.Value).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsCover, true));
            }
            TempData["SuccessMessage"] = "Đã xóa ảnh.";
            return RedirectToAction(nameof(ManagePhotos), new { facilityId = photo.FacilityId });
        }

        // 8. Quản Lý Dịch Vụ & Tiện Ích Cụm Sân (Nước uống, thuê vợt, tủ đồ...)
        [HttpGet]
        public async Task<IActionResult> ManageServices(int facilityId)
        {
            var facility = await ManagedFacilities()
                .Include(f => f.Services)
                .FirstOrDefaultAsync(f => f.Id == facilityId);

            if (facility == null)
            {
                TempData["ErrorMessage"] = "Cụm sân không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            return View(facility);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddService(int facilityId, string name, decimal price, string unit)
        {
            if (!await CanManageFacilityAsync(facilityId)) return DenyAccess();
            if (string.IsNullOrWhiteSpace(name))
            {
                TempData["ErrorMessage"] = "Tên dịch vụ không được để trống.";
                return RedirectToAction(nameof(ManageServices), new { facilityId });
            }

            // Giá âm sẽ làm giảm tổng tiền đơn khi khách chọn dịch vụ kèm theo
            if (price is < 0 or > MaxPrice)
            {
                TempData["ErrorMessage"] = $"Giá dịch vụ phải từ 0đ tới {MaxPrice:N0}đ.";
                return RedirectToAction(nameof(ManageServices), new { facilityId });
            }

            name = name.Trim();
            unit = string.IsNullOrWhiteSpace(unit) ? "Lần" : unit.Trim();
            if (name.Length > 150 || unit.Length > 50)
            {
                TempData["ErrorMessage"] = "Tên dịch vụ tối đa 150 ký tự, đơn vị tối đa 50 ký tự.";
                return RedirectToAction(nameof(ManageServices), new { facilityId });
            }

            var service = new DACN.Models.FacilityService
            {
                FacilityId = facilityId,
                Name = name,
                Price = price,
                Unit = unit,
                IsActive = true
            };

            await _unitOfWork.FacilityServices.AddAsync(service);
            await _unitOfWork.CompleteAsync();

            TempData["SuccessMessage"] = $"Thêm dịch vụ \"{name}\" thành công!";
            return RedirectToAction(nameof(ManageServices), new { facilityId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteService(int serviceId, int facilityId)
        {
            var service = await _unitOfWork.FacilityServices.GetByIdAsync(serviceId);
            if (service != null && !await CanManageFacilityAsync(service.FacilityId)) return DenyAccess();
            if (service != null)
            {
                // Dịch vụ đã từng được đặt kèm trong đơn thì không thể xóa (khóa ngoại Restrict, cần giữ lịch sử hóa đơn)
                // => chuyển sang "Tạm ngưng" để khách không chọn được nữa.
                bool usedInBookings = await _unitOfWork.BookingServiceDetails.AnyAsync(d => d.FacilityServiceId == serviceId);
                if (usedInBookings)
                {
                    service.IsActive = false;
                    await _unitOfWork.CompleteAsync();
                    TempData["SuccessMessage"] = $"Dịch vụ \"{service.Name}\" đã có trong lịch sử đơn đặt sân nên được chuyển sang Tạm ngưng thay vì xóa.";
                }
                else
                {
                    _unitOfWork.FacilityServices.Remove(service);
                    await _unitOfWork.CompleteAsync();
                    TempData["SuccessMessage"] = "Đã xóa dịch vụ thành công!";
                }
            }

            return RedirectToAction(nameof(ManageServices), new { facilityId });
        }

        // 8b. Thống kê doanh thu (biểu đồ theo ngày / tháng / sân con / khung giờ) — chỉ Chủ sân
        [HttpGet]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> Statistics(int? facilityId, int range = 30)
        {
            if (range is not (7 or 30 or 90 or 365)) range = 30;

            var facilities = await ManagedFacilities().OrderBy(f => f.Name).ToListAsync();
            var facilityIds = facilities.Select(f => f.Id).ToList();
            if (facilityId.HasValue && facilityId.Value > 0)
            {
                if (!facilityIds.Contains(facilityId.Value)) return DenyAccess();
                facilityIds = new List<int> { facilityId.Value };
            }

            var today = DateOnly.FromDateTime(DateTime.Today);
            var from = today.AddDays(-(range - 1));
            var prevFrom = from.AddDays(-range);
            var yearFrom = new DateOnly(today.Year, today.Month, 1).AddMonths(-11);
            var earliest = prevFrom < yearFrom ? prevFrom : yearFrom;

            var bookings = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court)
                .Include(b => b.Customer)
                .Where(b => b.Court != null && facilityIds.Contains(b.Court.FacilityId) && b.BookingDate >= earliest && b.BookingDate <= today)
                .ToListAsync();

            static bool IsRevenue(Booking b) => BookingRules.RevenueOf(b) > 0;

            var inRange = bookings.Where(b => b.BookingDate >= from).ToList();
            var revenueInRange = inRange.Where(IsRevenue).ToList();

            var vm = new RevenueStatisticsViewModel
            {
                SelectedFacilityId = facilityId,
                RangeDays = range,
                Facilities = facilities,
                TotalRevenue = revenueInRange.Sum(BookingRules.RevenueOf),
                PreviousRevenue = bookings.Where(b => b.BookingDate >= prevFrom && b.BookingDate < from).Where(IsRevenue).Sum(BookingRules.RevenueOf),
                TotalBookings = inRange.Count,
                PaidBookings = revenueInRange.Count,
                CancelledBookings = inRange.Count(b => b.Status == BookingStatus.Cancelled),
                PendingAmount = inRange.Where(b => b.Status != BookingStatus.Cancelled && b.PaymentStatus == PaymentStatus.Unpaid).Sum(b => b.TotalAmount)
            };
            vm.AverageBookingValue = vm.PaidBookings > 0 ? vm.TotalRevenue / vm.PaidBookings : 0;
            vm.CancellationRate = vm.TotalBookings > 0 ? (double)vm.CancelledBookings / vm.TotalBookings * 100 : 0;

            // Doanh thu theo ngày (với 365 ngày thì gom theo tuần cho dễ nhìn)
            if (range <= 90)
            {
                for (var d = from; d <= today; d = d.AddDays(1))
                {
                    var day = revenueInRange.Where(b => b.BookingDate == d).ToList();
                    vm.DailyRevenue.Add(new ChartPoint { Label = d.ToString("dd/MM"), Value = day.Sum(BookingRules.RevenueOf), Count = day.Count });
                }
            }
            else
            {
                for (var d = from; d <= today; d = d.AddDays(7))
                {
                    var end = d.AddDays(7);
                    var week = revenueInRange.Where(b => b.BookingDate >= d && b.BookingDate < end).ToList();
                    vm.DailyRevenue.Add(new ChartPoint { Label = d.ToString("dd/MM"), Value = week.Sum(BookingRules.RevenueOf), Count = week.Count });
                }
            }

            // Doanh thu 12 tháng gần nhất
            for (int i = 0; i < 12; i++)
            {
                var m = yearFrom.AddMonths(i);
                var month = bookings.Where(b => b.BookingDate.Year == m.Year && b.BookingDate.Month == m.Month).Where(IsRevenue).ToList();
                vm.MonthlyRevenue.Add(new ChartPoint { Label = m.ToString("MM/yyyy"), Value = month.Sum(BookingRules.RevenueOf), Count = month.Count });
            }

            // Đang xem nhiều cụm sân: ghi kèm tên cụm để phân biệt các sân trùng tên
            var facilityNames = facilities.ToDictionary(f => f.Id, f => f.Name);
            string CourtLabel(Court c) => facilityIds.Count > 1 && facilityNames.TryGetValue(c.FacilityId, out var fn) ? $"{c.Name} · {fn}" : c.Name;
            vm.RevenueByCourt = revenueInRange
                .GroupBy(b => b.CourtId) // theo Id: nhiều cụm sân cùng có "Sân 1" thì không cộng chung
                .Select(g => new ChartPoint { Label = CourtLabel(g.First().Court!), Value = g.Sum(BookingRules.RevenueOf), Count = g.Count() })
                .OrderByDescending(p => p.Value)
                .ToList();

            vm.BookingsByHour = inRange
                .Where(b => b.Status != BookingStatus.Cancelled)
                .GroupBy(b => b.StartTime.Hours)
                .OrderBy(g => g.Key)
                .Select(g => new ChartPoint { Label = $"{g.Key:00}h", Count = g.Count(), Value = g.Sum(b => b.TotalAmount) })
                .ToList();

            vm.TopCustomers = revenueInRange
                // Đơn tại quầy không có SĐT ghi dưới tài khoản nhân viên: không phải một khách thật
                .Where(b => !b.IsCounterBooking || !string.IsNullOrWhiteSpace(b.CustomerPhone))
                .GroupBy(b => string.IsNullOrWhiteSpace(b.CustomerPhone) ? b.CustomerId : b.CustomerPhone)
                .Select(g => new TopCustomerDto
                {
                    Name = g.First().CustomerName ?? g.First().Customer?.FullName ?? "Khách hàng",
                    Phone = g.First().CustomerPhone,
                    Bookings = g.Count(),
                    Spent = g.Sum(BookingRules.RevenueOf)
                })
                .OrderByDescending(c => c.Spent)
                .Take(5)
                .ToList();

            return View(vm);
        }

        // 8c. Đánh giá của khách hàng & phản hồi của chủ sân
        //     tab = "removed": xem các đánh giá đã gỡ (ai gỡ, lúc nào, lý do); Chủ sân khôi phục được
        [HttpGet]
        public async Task<IActionResult> Reviews(int? facilityId, string? tab)
        {
            var facilities = await ManagedFacilities().OrderBy(f => f.Name).ToListAsync();
            var ids = facilities.Select(f => f.Id).ToList();
            if (facilityId.HasValue && facilityId.Value > 0 && ids.Contains(facilityId.Value))
            {
                ids = new List<int> { facilityId.Value };
            }

            var reviews = await _unitOfWork.Reviews.Query()
                .Include(r => r.Customer)
                .Include(r => r.Facility)
                .Include(r => r.Booking).ThenInclude(b => b!.Court)
                .Where(r => ids.Contains(r.FacilityId))
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            var removed = await _unitOfWork.Reviews.Query().IgnoreQueryFilters()
                .Include(r => r.Customer)
                .Include(r => r.Facility)
                .Include(r => r.Booking).ThenInclude(b => b!.Court)
                .Where(r => r.DeletedAt != null && ids.Contains(r.FacilityId))
                .OrderByDescending(r => r.DeletedAt)
                .ToListAsync();
            var removerIds = removed.Where(r => r.DeletedById != null).Select(r => r.DeletedById!).Distinct().ToList();

            ViewBag.Facilities = facilities;
            ViewBag.SelectedFacilityId = facilityId;
            ViewBag.Tab = tab == "removed" ? "removed" : "visible";
            ViewBag.RemovedReviews = removed;
            ViewBag.RemoverNames = await _unitOfWork.Context.Users.AsNoTracking()
                .Where(u => removerIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName);
            ViewBag.CanRestore = IsOwner;
            return View(reviews);
        }

        /// <summary>Gỡ đánh giá (Chủ sân: mọi cụm sân, Quản lý sân: cụm được giao). Khách được báo; Quản lý gỡ thì Chủ sân cũng được báo.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteReview(int reviewId, string? reason, int? facilityId)
        {
            var review = await _unitOfWork.Reviews.Query()
                .Include(r => r.Facility)
                .FirstOrDefaultAsync(r => r.Id == reviewId);
            if (review == null || review.Facility == null || !await CanManageFacilityAsync(review.FacilityId)) return DenyAccess();

            ReviewRules.MarkDeleted(review, GetCurrentUserId(), reason, DateTime.UtcNow);
            await _unitOfWork.CompleteAsync();

            var facilityName = review.Facility.Name;
            await _notifications.NotifyUserAsync(review.CustomerId,
                $"Đánh giá của bạn cho {facilityName} đã bị gỡ",
                review.DeleteReason != null ? $"Lý do: {review.DeleteReason}" : "Đánh giá không còn hiển thị trên trang cụm sân.",
                "/Booking/MyBookings", "bi-star", "amber");

            // Quản lý sân gỡ đánh giá → báo Chủ sân sở hữu để kiểm soát (tránh gỡ đánh giá xấu cho đẹp sân)
            if (!IsOwner && review.Facility.OwnerId != GetCurrentUserId())
            {
                await _notifications.NotifyUserAsync(review.Facility.OwnerId,
                    $"{CurrentUserName()} đã gỡ một đánh giá {review.Rating}★ của {facilityName}",
                    review.DeleteReason != null ? $"Lý do: {review.DeleteReason}" : "Không ghi lý do.",
                    $"/Owner/Facility/Reviews?tab=removed&facilityId={review.FacilityId}", "bi-trash", "red");
            }

            TempData["SuccessMessage"] = "Đã gỡ đánh giá. Đánh giá không còn hiển thị và không tính vào điểm trung bình.";
            return RedirectToAction(nameof(Reviews), new { facilityId });
        }

        /// <summary>Khôi phục đánh giá đã gỡ (chỉ Chủ sân).</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> RestoreReview(int reviewId, int? facilityId)
        {
            var review = await _unitOfWork.Reviews.Query().IgnoreQueryFilters()
                .FirstOrDefaultAsync(r => r.Id == reviewId && r.DeletedAt != null);
            if (review == null || !await CanManageFacilityAsync(review.FacilityId)) return DenyAccess();

            ReviewRules.Restore(review);
            await _unitOfWork.CompleteAsync();

            TempData["SuccessMessage"] = "Đã khôi phục đánh giá, đánh giá hiển thị lại trên trang cụm sân.";
            return RedirectToAction(nameof(Reviews), new { facilityId, tab = "removed" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReplyReview(int reviewId, string? reply, int? facilityId)
        {
            var review = await _unitOfWork.Reviews.GetByIdAsync(reviewId);
            if (review == null || !await CanManageFacilityAsync(review.FacilityId)) return DenyAccess();

            review.OwnerReply = string.IsNullOrWhiteSpace(reply) ? null : reply.Trim();
            if (review.OwnerReply?.Length > 1000) review.OwnerReply = review.OwnerReply[..1000];
            await _unitOfWork.CompleteAsync();

            TempData["SuccessMessage"] = review.OwnerReply == null ? "Đã gỡ phản hồi." : "Đã gửi phản hồi cho khách hàng.";
            return RedirectToAction(nameof(Reviews), new { facilityId });
        }

        // 9. Thêm Cụm Sân Mới (Create Facility)
        //    Chủ sân tạo: hiển thị cho khách ngay. Quản lý sân tạo: chờ Chủ sân duyệt (Hệ thống › Duyệt cụm sân).
        [HttpGet]
        public async Task<IActionResult> CreateFacility()
        {
            var sportTypes = await _unitOfWork.SportTypes.GetAllAsync();
            var cities = await _unitOfWork.CityProvinces.GetAllAsync();

            ViewBag.SportTypes = new SelectList(sportTypes, "Id", "Name");
            ViewBag.Cities = new SelectList(cities, "Id", "Name");

            // Gợi ý sẵn 1 khung giờ cao điểm buổi tối, chủ sân có thể sửa hoặc xóa
            return View(new CreateFacilityViewModel
            {
                PeakSlots = { new PeakSlotInput { StartTime = "17:00", EndTime = "22:00", Price = 250000m } }
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(80 * 1024 * 1024)]
        [RequestFormLimits(MultipartBodyLengthLimit = 80 * 1024 * 1024)]
        public async Task<IActionResult> CreateFacility(CreateFacilityViewModel model)
        {
            var userId = GetCurrentUserId();
            var byManager = !IsOwner;

            // Tiền đặt sân chảy vào ví của Chủ sân sở hữu cụm sân => cụm sân do Quản lý thêm thuộc về Chủ sân
            var ownerId = userId;
            if (byManager)
            {
                var now = DateTimeOffset.UtcNow;
                ownerId = await _unitOfWork.Context.Users
                    .Where(u => u.Role == UserRole.Owner && (u.LockoutEnd == null || u.LockoutEnd < now))
                    .OrderBy(u => u.CreatedAt)
                    .Select(u => u.Id)
                    .FirstOrDefaultAsync() ?? "";
                if (ownerId == "")
                    ModelState.AddModelError(string.Empty, "Hệ thống chưa có tài khoản Chủ sân để duyệt cụm sân. Hãy liên hệ Chủ sân.");
            }

            // Khung giờ lên giá: bỏ qua dòng để trống, báo lỗi dòng nhập dở / sai
            var peakRanges = new List<(TimeSpan Start, TimeSpan End, decimal Price)>();
            var peakRows = (model.PeakSlots ?? new()).Where(p => !string.IsNullOrWhiteSpace(p.StartTime) || !string.IsNullOrWhiteSpace(p.EndTime) || p.Price.HasValue).ToList();
            for (int i = 0; i < peakRows.Count; i++)
            {
                var p = peakRows[i];
                if (!TryParseRange(p.StartTime, p.EndTime, out var ps, out var pe) || ps >= pe)
                    ModelState.AddModelError(string.Empty, $"Khung giờ lên giá #{i + 1}: giờ bắt đầu phải nhỏ hơn giờ kết thúc.");
                else if (p.Price is not (> 0 and <= MaxPrice))
                    ModelState.AddModelError(string.Empty, $"Khung giờ lên giá #{i + 1}: giá phải lớn hơn 0đ và tối đa {MaxPrice:N0}đ.");
                else
                    peakRanges.Add((ps, pe, p.Price.Value));
            }
            if (model.Photos?.Count(f => f != null && f.Length > 0) > MaxPhotosPerFacility)
                ModelState.AddModelError(string.Empty, $"Mỗi cụm sân tối đa {MaxPhotosPerFacility} ảnh.");
            await ValidateLookupIdsAsync(model.SportTypeId, model.CityId);

            // Giờ đóng cửa nhỏ hơn giờ mở cửa = mở qua nửa đêm (vd 16:00 → 02:00); bằng nhau = mở cửa 24/24.
            if (!ModelState.IsValid)
            {
                var sportTypes = await _unitOfWork.SportTypes.GetAllAsync();
                var cities = await _unitOfWork.CityProvinces.GetAllAsync();
                ViewBag.SportTypes = new SelectList(sportTypes, "Id", "Name", model.SportTypeId);
                ViewBag.Cities = new SelectList(cities, "Id", "Name", model.CityId);
                return View(model);
            }

            var facility = new Facility
            {
                OwnerId = ownerId,
                Name = model.Name.Trim(),
                SportTypeId = model.SportTypeId,
                CityId = model.CityId,
                DistrictName = model.DistrictName?.Trim(),
                Address = model.Address.Trim(),
                OpeningTime = model.OpeningTime,
                ClosingTime = model.ClosingTime,
                Description = model.Description?.Trim(),
                // Không nhập tọa độ: Google Maps tìm theo địa chỉ (xem FacilityMap)
                // Chủ sân tạo: hiển thị ngay. Quản lý sân tạo: chờ Chủ sân duyệt mới hiển thị cho khách.
                ApprovalStatus = byManager ? FacilityApprovalStatus.Pending : FacilityApprovalStatus.Approved,
                ApprovedAt = byManager ? null : DateTime.UtcNow
            };

            await _unitOfWork.Facilities.AddAsync(facility);
            await _unitOfWork.CompleteAsync();

            if (byManager)
            {
                // Người đề xuất tự phụ trách cụm sân này để thiết lập sân con, bảng giá trong lúc chờ duyệt
                _unitOfWork.Context.FacilityStaffs.Add(new FacilityStaff { FacilityId = facility.Id, UserId = userId, AssignedAt = DateTime.UtcNow });
                await _unitOfWork.CompleteAsync();
            }

            // Tự động tạo 1 sân con ban đầu cho cụm sân
            var court = new Court
            {
                FacilityId = facility.Id,
                Name = string.IsNullOrWhiteSpace(model.InitialCourtName) ? "Sân 1" : model.InitialCourtName.Trim(),
                IsActive = true
            };

            await _unitOfWork.Courts.AddAsync(court);
            await _unitOfWork.CompleteAsync();

            // Khung giá: giá thường phủ toàn bộ giờ hoạt động (sân mở qua đêm: 2 khung trước / sau 24:00),
            // sau đó áp các khung giờ lên giá chủ sân nhập (khung nhập sau được ưu tiên nếu chồng lấn)
            var slots = TimeSlotPlanner.DefaultSlots(court.Id, facility, model.InitialPrice > 0 ? model.InitialPrice : TimeSlotPlanner.DefaultPrice);
            var outsideHours = new List<string>();
            foreach (var (ps, pe, price) in peakRanges)
            {
                if (!TimeSlotPlanner.ApplyPriceRange(slots, court.Id, facility, ps, pe, price, isPeakHour: true))
                    outsideHours.Add($"{BookingRules.Hm(ps)}–{BookingRules.Hm(pe)}");
            }
            foreach (var slot in slots.OrderBy(s => s.StartTime))
            {
                await _unitOfWork.TimeSlots.AddAsync(slot);
            }

            // Thêm các dịch vụ cơ bản
            var defaultWater = new DACN.Models.FacilityService
            {
                FacilityId = facility.Id,
                Name = "Nước suối đóng chai",
                Price = 10000m,
                Unit = "Chai",
                IsActive = true
            };
            var defaultBibs = new DACN.Models.FacilityService
            {
                FacilityId = facility.Id,
                Name = "Bộ áo pitch phân đội",
                Price = 30000m,
                Unit = "Bộ/Trận",
                IsActive = true
            };
            await _unitOfWork.FacilityServices.AddAsync(defaultWater);
            await _unitOfWork.FacilityServices.AddAsync(defaultBibs);
            await _unitOfWork.CompleteAsync();

            // Ảnh tải lên từ máy
            var photoFiles = (model.Photos ?? new()).Where(f => f != null && f.Length > 0).ToList();
            var (photosAdded, photosSkipped) = photoFiles.Count > 0 ? await SavePhotosAsync(facility.Id, photoFiles) : (0, new List<string>());
            var warnings = new List<string>();
            if (photosSkipped.Count > 0) warnings.Add("Không tải được ảnh: " + string.Join("; ", photosSkipped.Take(5)) + (photosSkipped.Count > 5 ? "…" : ""));
            if (outsideHours.Count > 0) warnings.Add($"Bỏ qua khung giờ lên giá nằm ngoài giờ hoạt động: {string.Join(", ", outsideHours)}.");
            if (warnings.Count > 0) TempData["ErrorMessage"] = string.Join(" ", warnings);

            if (byManager)
            {
                await _notifications.NotifyOwnersAsync($"Cụm sân mới chờ duyệt: {facility.Name}",
                    $"{CurrentUserName()} vừa thêm cụm sân \"{facility.Name}\" ({facility.Address}). Duyệt để khách thấy và đặt sân online.",
                    "/Admin/Facilities?status=pending", "bi-building-add", "blue");
                TempData["SuccessMessage"] = $"Đã gửi cụm sân \"{facility.Name}\" cho Chủ sân duyệt. Trong lúc chờ bạn vẫn thiết lập được sân con, bảng giá, dịch vụ; khách chỉ thấy sau khi được duyệt.";
            }
            else
            {
                TempData["SuccessMessage"] = $"Tạo cụm sân \"{facility.Name}\" thành công kèm sân con và bảng giá ban đầu! Bạn có thể giao Quản lý sân phụ trách ở trang Cụm sân.";
            }
            var extras = new List<string>();
            if (photosAdded > 0) extras.Add($"{photosAdded} ảnh");
            if (peakRanges.Count > outsideHours.Count) extras.Add($"{peakRanges.Count - outsideHours.Count} khung giờ lên giá");
            if (extras.Count > 0) TempData["SuccessMessage"] += $" Đã lưu {string.Join(" và ", extras)}.";
            return RedirectToAction(nameof(Index));
        }

        // 10. Chỉnh sửa thông tin Cụm Sân (Edit Facility) — chỉ Chủ sân
        [HttpGet]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> EditFacility(int id)
        {
            var facility = await _unitOfWork.Facilities.GetByIdAsync(id);
            if (facility == null)
            {
                TempData["ErrorMessage"] = "Cụm sân không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            var sportTypes = await _unitOfWork.SportTypes.GetAllAsync();
            var cities = await _unitOfWork.CityProvinces.GetAllAsync();

            ViewBag.SportTypes = new SelectList(sportTypes, "Id", "Name", facility.SportTypeId);
            ViewBag.Cities = new SelectList(cities, "Id", "Name", facility.CityId);

            var model = new EditFacilityViewModel
            {
                Id = facility.Id,
                Name = facility.Name,
                SportTypeId = facility.SportTypeId,
                CityId = facility.CityId,
                DistrictName = facility.DistrictName,
                Address = facility.Address,
                OpeningTime = facility.OpeningTime,
                ClosingTime = facility.ClosingTime,
                Description = facility.Description,
                Latitude = facility.Latitude,
                Longitude = facility.Longitude
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> EditFacility(EditFacilityViewModel model)
        {
            // Kiểm tra quyền TRƯỚC mọi truy vấn khác: không để lộ đơn đặt sân của cụm sân người khác qua thông báo lỗi
            var facility = await ManagedFacilities().FirstOrDefaultAsync(f => f.Id == model.Id);
            if (facility == null)
            {
                return DenyAccess();
            }

            await ValidateLookupIdsAsync(model.SportTypeId, model.CityId);

            // Đổi giờ hoạt động: không được làm "mồ côi" các đơn sắp tới nằm ngoài giờ mới
            if (ModelState.IsValid)
            {
                var newHours = new Facility { OpeningTime = model.OpeningTime, ClosingTime = model.ClosingTime };
                var today = DateOnly.FromDateTime(DateTime.Today);
                var holdThreshold = BookingRules.HoldThreshold(DateTime.UtcNow);
                var upcoming = await _unitOfWork.Bookings.Query()
                    .Where(BookingRules.IsActive(holdThreshold))
                    .Where(b => b.Court != null && b.Court.FacilityId == model.Id && b.BookingDate >= today)
                    .Select(b => new { b.Id, b.BookingDate, b.StartTime, b.EndTime })
                    .ToListAsync();
                var outside = upcoming.Where(b => !BookingRules.IsWithinOpenHours(newHours, b.StartTime, b.EndTime)).ToList();
                if (outside.Any())
                {
                    ModelState.AddModelError(nameof(model.ClosingTime),
                        $"Có {outside.Count} đơn sắp tới nằm ngoài giờ hoạt động mới (vd #BK-{outside[0].Id} ngày {outside[0].BookingDate:dd/MM} {BookingRules.Hm(outside[0].StartTime)}–{BookingRules.Hm(outside[0].EndTime)}). Hãy xử lý các đơn đó trước.");
                }
            }

            if (!ModelState.IsValid)
            {
                var sportTypes = await _unitOfWork.SportTypes.GetAllAsync();
                var cities = await _unitOfWork.CityProvinces.GetAllAsync();
                ViewBag.SportTypes = new SelectList(sportTypes, "Id", "Name", model.SportTypeId);
                ViewBag.Cities = new SelectList(cities, "Id", "Name", model.CityId);
                return View(model);
            }

            // Đổi địa chỉ thì tọa độ cũ (nếu có) không còn đúng: bỏ đi để Google Maps tìm theo địa chỉ mới
            bool locationChanged = facility.CityId != model.CityId
                || !string.Equals(facility.DistrictName ?? "", model.DistrictName?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(facility.Address ?? "", model.Address.Trim(), StringComparison.OrdinalIgnoreCase);

            facility.Name = model.Name.Trim();
            facility.SportTypeId = model.SportTypeId;
            facility.CityId = model.CityId;
            facility.DistrictName = model.DistrictName?.Trim();
            facility.Address = model.Address.Trim();
            facility.OpeningTime = model.OpeningTime;
            facility.ClosingTime = model.ClosingTime;
            facility.Description = model.Description?.Trim();
            if (locationChanged || !FacilityMap.HasCoordinates(facility))
            {
                facility.Latitude = null;
                facility.Longitude = null;
            }

            // Bảng giá các sân con tự khớp theo giờ hoạt động mới
            int trimmed = 0, added = 0;
            var courts = await _unitOfWork.Courts.Query().Include(c => c.TimeSlots).Where(c => c.FacilityId == facility.Id).ToListAsync();
            foreach (var court in courts)
            {
                var toRemove = new List<TimeSlot>();
                var toAdd = new List<TimeSlot>();
                var (t, a) = TimeSlotPlanner.Normalize(court.Id, court.TimeSlots, facility, toRemove, toAdd);
                trimmed += t; added += a;
                foreach (var s in toRemove) _unitOfWork.TimeSlots.Remove(s);
                foreach (var s in toAdd) await _unitOfWork.TimeSlots.AddAsync(s);
            }

            _unitOfWork.Facilities.Update(facility);
            await _unitOfWork.CompleteAsync();

            TempData["SuccessMessage"] = $"Cập nhật cụm sân \"{facility.Name}\" thành công!"
                + (trimmed + added > 0 ? $" Bảng giá đã tự điều chỉnh theo giờ mới ({trimmed} khung được cắt bớt, {added} khung được thêm — kiểm tra lại giá trong mục Khung giờ & giá)." : "");
            return RedirectToAction(nameof(Index));
        }

        /// <summary>Lý do cụm sân chưa xóa được (null = xóa được): còn lịch đặt sắp tới, hoặc đã có lịch sử đặt sân.</summary>
        private async Task<string?> DeleteBlockerAsync(int facilityId)
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var holdThreshold = BookingRules.HoldThreshold(DateTime.UtcNow);
            var facilityBookings = _unitOfWork.Bookings.Query()
                .Where(b => b.Court != null && b.Court.FacilityId == facilityId);

            var upcomingBookings = await facilityBookings
                .Where(BookingRules.IsActive(holdThreshold))
                .CountAsync(b => b.BookingDate >= today);
            if (upcomingBookings > 0)
                return $"Không thể xóa cụm sân này vì đang có {upcomingBookings} lịch đặt sân sắp diễn ra.";

            // Đơn đặt sân (kể cả đơn cũ / đã hủy) tham chiếu tới sân con bằng khóa ngoại Restrict
            // và là lịch sử doanh thu => không xóa được cụm sân, hướng dẫn tạm ngưng các sân con.
            if (await facilityBookings.AnyAsync())
                return "Cụm sân đã có lịch sử đặt sân nên không thể xóa (cần giữ lại hóa đơn, doanh thu). Hãy chuyển các sân con sang trạng thái Tạm ngưng.";

            return null;
        }

        // 11. Xóa Cụm Sân (Delete Facility)
        //     Chủ sân: xóa ngay (cũng là "Đồng ý xóa" khi Quản lý sân đã gửi yêu cầu).
        //     Quản lý sân: chỉ gửi yêu cầu xóa, cụm sân bị xóa khi Chủ sân đồng ý.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteFacility(int id, string? reason, string? returnUrl)
        {
            var facility = await ManagedFacilities()
                .Include(f => f.Courts)
                .FirstOrDefaultAsync(f => f.Id == id);

            if (facility == null)
            {
                return DenyAccess();
            }

            var blocker = await DeleteBlockerAsync(id);
            if (blocker != null)
            {
                TempData["ErrorMessage"] = blocker;
                return BackTo(returnUrl);
            }

            if (!IsOwner)
            {
                if (facility.DeletionRequestedAt != null)
                {
                    TempData["ErrorMessage"] = $"Cụm sân \"{facility.Name}\" đã có yêu cầu xóa, đang chờ Chủ sân duyệt.";
                    return BackTo(returnUrl);
                }

                facility.DeletionRequestedAt = DateTime.UtcNow;
                facility.DeletionRequestedById = GetCurrentUserId();
                var note = reason?.Trim();
                facility.DeletionRequestNote = string.IsNullOrEmpty(note) ? null : (note.Length > 500 ? note[..500] : note);
                await _unitOfWork.CompleteAsync();

                await _notifications.NotifyOwnersAsync($"Yêu cầu xóa cụm sân: {facility.Name}",
                    $"{CurrentUserName()} đề nghị xóa cụm sân \"{facility.Name}\"." + (facility.DeletionRequestNote != null ? $" Lý do: {facility.DeletionRequestNote}" : ""),
                    "/Admin/Facilities?status=deletion", "bi-trash", "red");
                TempData["SuccessMessage"] = $"Đã gửi yêu cầu xóa cụm sân \"{facility.Name}\". Cụm sân chỉ bị xóa khi Chủ sân đồng ý.";
                return BackTo(returnUrl);
            }

            var requesterId = facility.DeletionRequestedById;
            var name = facility.Name;
            // Các cặp sân dùng chung mặt sân không tự xóa theo cụm sân (khóa ngoại Restrict)
            var deletedCourtIds = facility.Courts.Select(c => c.Id).ToList();
            _unitOfWork.Context.CourtLinks.RemoveRange(await _unitOfWork.Context.CourtLinks.Where(l => deletedCourtIds.Contains(l.CourtId)).ToListAsync());
            _unitOfWork.Facilities.Remove(facility);
            await _unitOfWork.CompleteAsync();

            if (requesterId != null && requesterId != GetCurrentUserId())
            {
                await _notifications.NotifyUserAsync(requesterId, $"Chủ sân đã đồng ý xóa cụm sân {name}",
                    "Cụm sân đã được xóa khỏi hệ thống theo yêu cầu của bạn.", "/Owner/Facility/Index", "bi-trash", "green");
            }

            TempData["SuccessMessage"] = $"Đã xóa cụm sân \"{name}\" thành công!";
            return BackTo(returnUrl);
        }

        // 11b. Hủy yêu cầu xóa cụm sân: Quản lý sân rút lại yêu cầu, hoặc Chủ sân từ chối (giữ lại cụm sân)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelDeletionRequest(int id, string? returnUrl)
        {
            var facility = await ManagedFacilities().FirstOrDefaultAsync(f => f.Id == id);
            if (facility == null) return DenyAccess();
            if (facility.DeletionRequestedAt == null) return BackTo(returnUrl);

            var requesterId = facility.DeletionRequestedById;
            facility.DeletionRequestedAt = null;
            facility.DeletionRequestedById = null;
            facility.DeletionRequestNote = null;
            await _unitOfWork.CompleteAsync();

            if (IsOwner && requesterId != null && requesterId != GetCurrentUserId())
            {
                await _notifications.NotifyUserAsync(requesterId, $"Chủ sân giữ lại cụm sân {facility.Name}",
                    "Yêu cầu xóa cụm sân của bạn không được duyệt.", "/Owner/Facility/Index", "bi-x-octagon", "red");
            }

            TempData["SuccessMessage"] = IsOwner
                ? $"Đã từ chối yêu cầu xóa, giữ lại cụm sân \"{facility.Name}\"."
                : $"Đã hủy yêu cầu xóa cụm sân \"{facility.Name}\".";
            return BackTo(returnUrl);
        }

        // 12. Xác nhận / từ chối biên lai chuyển khoản của khách
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyPayment(int bookingId, bool approve, string? reason)
        {
            var booking = await _unitOfWork.Bookings.Query().FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || !await CanManageCourtAsync(booking.CourtId)) return DenyAccess();

            var result = await _bookingService.VerifyPaymentAsync(bookingId, approve, reason, GetCurrentUserId());
            TempData[result.IsSuccess ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            return BackToReferer(nameof(Bookings));
        }

        // 13. Danh sách đơn bị hủy cần hoàn tiền / đã hoàn tiền — chỉ Chủ sân
        [HttpGet]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> Refunds(int? facilityId, bool done = false)
        {
            var facilities = await ManagedFacilities().ToListAsync();
            var ids = facilities.Select(f => f.Id).ToList();
            if (facilityId.HasValue && facilityId > 0 && ids.Contains(facilityId.Value)) ids = new List<int> { facilityId.Value };

            var targetStatus = done ? PaymentStatus.Refunded : PaymentStatus.RefundPending;
            var bookings = await _unitOfWork.Bookings.Query()
                .Include(b => b.Customer)
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .Where(b => b.Court != null && ids.Contains(b.Court.FacilityId) && b.PaymentStatus == targetStatus)
                .OrderByDescending(b => done ? b.RefundedAt : b.CancelledAt)
                .Take(200)
                .ToListAsync();

            ViewBag.Facilities = facilities;
            ViewBag.SelectedFacilityId = facilityId;
            ViewBag.Done = done;
            // Đơn đã trả bằng ví: bấm hoàn là chuyển tiền thật từ ví Chủ sân sang ví khách
            var listedIds = bookings.Select(b => b.Id).ToList();
            ViewBag.WalletPaidIds = (await _unitOfWork.Context.BankTransactions.AsNoTracking()
                .Where(t => t.Type == BankTransactionType.Payment && t.BookingId != null && listedIds.Contains(t.BookingId.Value))
                .Select(t => t.BookingId!.Value).ToListAsync()).ToHashSet();
            ViewBag.PendingTotal = await _unitOfWork.Bookings.Query()
                .Where(b => b.Court != null && ids.Contains(b.Court.FacilityId) && b.PaymentStatus == PaymentStatus.RefundPending)
                .SumAsync(b => (decimal?)(b.RefundAmount ?? b.TotalAmount)) ?? 0;
            return View(bookings);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> MarkRefunded(int bookingId, string? note, [FromServices] IPaymentService payments)
        {
            var booking = await _unitOfWork.Bookings.Query().FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || !await CanManageCourtAsync(booking.CourtId)) return DenyAccess();

            bool paidByWallet = await _unitOfWork.Context.BankTransactions
                .AnyAsync(t => t.BookingId == bookingId && t.Type == BankTransactionType.Payment);
            if (paidByWallet)
            {
                var refund = await payments.RefundToWalletAsync(bookingId, GetCurrentUserId(), note);
                TempData[refund.Success ? "SuccessMessage" : "ErrorMessage"] = refund.Message;
            }
            else
            {
                var result = await _bookingService.MarkRefundedAsync(bookingId, note, GetCurrentUserId());
                TempData[result.IsSuccess ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            }
            return BackToReferer(nameof(Refunds));
        }

        /// <summary>Quay lại trang trước (giữ bộ lọc) nếu là link nội bộ, không thì về action mặc định.</summary>
        private IActionResult BackToReferer(string fallbackAction)
        {
            var referer = Request.Headers.Referer.ToString();
            if (!string.IsNullOrEmpty(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var refUri)
                && Url.IsLocalUrl(refUri.PathAndQuery) && refUri.Host == Request.Host.Host)
            {
                return LocalRedirect(refUri.PathAndQuery);
            }
            return RedirectToAction(fallbackAction);
        }
    }
}
