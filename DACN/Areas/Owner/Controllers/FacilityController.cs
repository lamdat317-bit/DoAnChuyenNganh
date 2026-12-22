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
    /// <summary>Danh sách cụm sân, giao Quản lý sân, tạo / sửa / xóa cụm sân.</summary>
    public class FacilityController : FacilityAreaController
    {
        public FacilityController(IUnitOfWork unitOfWork, INotificationService notifications)
            : base(unitOfWork, notifications)
        {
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

            var today = DateOnly.FromDateTime(VnTime.Today);
            var todayBookings = await _unitOfWork.Bookings.Query()
                .Where(b => courtIds.Contains(b.CourtId) && b.BookingDate == today)
                .ToListAsync();

            ViewBag.TotalFacilities = facilities.Count;
            ViewBag.TotalCourts = courtIds.Count;
            ViewBag.TodayBookingsCount = todayBookings.Count(b => b.Status != BookingStatus.Cancelled);
            if (IsOwner) // doanh thu chỉ Chủ sân được xem
                ViewBag.TodayRevenue = todayBookings.Sum(BookingRules.RevenueOf);

            // Lịch bảo trì đang diễn ra / sắp tới của từng sân con (hiện nhãn trên thẻ sân)
            var now = VnTime.Now;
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

            // Cụm sân, sân con, bảng giá, dịch vụ và ảnh lưu cùng nhau: lỗi giữa chừng thì không để lại cụm sân dở dang
            await using var transaction = await _unitOfWork.BeginTransactionAsync();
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
                CourtType = CourtTypes.Normalize(model.InitialCourtType),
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
            await transaction.CommitAsync();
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
                var today = DateOnly.FromDateTime(VnTime.Today);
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
            var today = DateOnly.FromDateTime(VnTime.Today);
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
    }
}
