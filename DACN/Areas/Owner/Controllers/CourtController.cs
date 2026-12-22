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
    /// <summary>Sân con: bảng lịch, thêm / tạm ngưng sân, sân dùng chung mặt sân và bảng giá theo khung giờ.</summary>
    public class CourtController : FacilityAreaController
    {
        private readonly IBookingService _bookingService;
        private readonly ICourtOperationsService _courtOps;

        public CourtController(IUnitOfWork unitOfWork, INotificationService notifications, IBookingService bookingService, ICourtOperationsService courtOps)
            : base(unitOfWork, notifications)
        {
            _bookingService = bookingService;
            _courtOps = courtOps;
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
                    return RedirectToAction(nameof(FacilityController.CreateFacility));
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
                selectedDate = DateOnly.FromDateTime(VnTime.Today);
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
                ViewBag.TodayDate = DateOnly.FromDateTime(VnTime.Today).ToString("yyyy-MM-dd");
                return View(scheduleModel);
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction(nameof(FacilityController.Index));
            }
        }

        // 3. Thêm Sân Con Mới vào Cụm Sân
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddCourt(int facilityId, string name, string? courtType)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                TempData["ErrorMessage"] = "Tên sân không được để trống.";
                return RedirectToAction(nameof(FacilityController.Index));
            }
            name = name.Trim();
            if (name.Length > 100)
            {
                TempData["ErrorMessage"] = "Tên sân tối đa 100 ký tự.";
                return RedirectToAction(nameof(FacilityController.Index));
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
                CourtType = CourtTypes.Normalize(courtType),
                IsActive = true
            };

            await using var transaction = await _unitOfWork.BeginTransactionAsync();
            await _unitOfWork.Courts.AddAsync(court);
            await _unitOfWork.CompleteAsync();

            // Tự động thêm khung giờ mặc định cho sân con (sân mở qua đêm: 2 khung)
            foreach (var slot in TimeSlotPlanner.DefaultSlots(court.Id, facility))
            {
                await _unitOfWork.TimeSlots.AddAsync(slot);
            }
            await _unitOfWork.CompleteAsync();
            await transaction.CommitAsync();

            TempData["SuccessMessage"] = $"Thêm sân con \"{name}\" thành công với khung giờ hoạt động mặc định!";
            return RedirectToAction(nameof(FacilityController.Index));
        }

        // 3b. Sửa tên và loại sân con
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditCourt(int courtId, string? name, string? courtType)
        {
            if (!await CanManageCourtAsync(courtId)) return DenyAccess();
            var court = await _unitOfWork.Courts.GetByIdAsync(courtId);
            name = name?.Trim();
            if (court == null || string.IsNullOrEmpty(name) || name.Length > 100)
            {
                TempData["ErrorMessage"] = "Tên sân phải có từ 1 đến 100 ký tự.";
                return RedirectToAction(nameof(FacilityController.Index));
            }
            court.Name = name;
            court.CourtType = CourtTypes.Normalize(courtType);
            await _unitOfWork.CompleteAsync();
            TempData["SuccessMessage"] = $"Đã lưu {court.Name} (loại: {court.CourtType}).";
            return RedirectToAction(nameof(FacilityController.Index));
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
                return RedirectToAction(nameof(FacilityController.Index));
            }

            court.IsActive = !court.IsActive;
            _unitOfWork.Courts.Update(court);
            await _unitOfWork.CompleteAsync();

            TempData["SuccessMessage"] = $"Đã chuyển trạng thái sân \"{court.Name}\" sang: [{(court.IsActive ? "Đang hoạt động" : "Tạm ngưng / Bảo trì")}].";

            // Tạm ngưng chỉ chặn đơn mới: các đơn đã đặt vẫn còn hiệu lực nên phải nhắc xử lý, không thì khách tới mà sân đóng
            if (!court.IsActive)
            {
                var upcoming = await _courtOps.GetAffectedBookingsAsync(courtId, VnTime.Now, VnTime.Now.AddYears(1), includeShared: false);
                if (upcoming.Count > 0)
                {
                    var sample = string.Join(", ", upcoming.Take(5).Select(b => $"#BK-{b.Id} ({b.BookingDate:dd/MM} {BookingRules.Hm(b.StartTime)})"));
                    TempData["WarningMessage"] = $"Sân \"{court.Name}\" vẫn còn {upcoming.Count} đơn sắp tới chưa xử lý: {sample}{(upcoming.Count > 5 ? "…" : "")}. Hãy chuyển sang sân khác hoặc hủy các đơn này ở trang Đơn đặt sân để khách không tới mà sân đang đóng.";
                }
            }
            return RedirectToAction(nameof(FacilityController.Index));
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
            return RedirectToAction(nameof(FacilityController.Index));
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
                return RedirectToAction(nameof(FacilityController.Index));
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
    }
}
