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
    /// <summary>Lịch bảo trì sân con.</summary>
    public class MaintenanceController : FacilityAreaController
    {
        private readonly ICourtOperationsService _courtOps;

        public MaintenanceController(IUnitOfWork unitOfWork, INotificationService notifications, ICourtOperationsService courtOps)
            : base(unitOfWork, notifications)
        {
            _courtOps = courtOps;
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
                    return RedirectToAction(nameof(FacilityController.Index));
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
            var now = VnTime.Now;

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
            TempData["SuccessMessage"] = m.EndAt > VnTime.Now && m.StartAt <= VnTime.Now
                ? "Đã kết thúc bảo trì, sân nhận đặt trở lại."
                : "Đã xóa lịch bảo trì.";
            return RedirectToAction(nameof(Maintenance), new { facilityId });
        }
    }
}
