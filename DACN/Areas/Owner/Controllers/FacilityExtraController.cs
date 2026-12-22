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
    /// <summary>Dịch vụ tiện ích bán kèm (nước, thuê bóng, thuê vợt...).</summary>
    public class FacilityExtraController : FacilityAreaController
    {
        public FacilityExtraController(IUnitOfWork unitOfWork, INotificationService notifications)
            : base(unitOfWork, notifications)
        {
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
                return RedirectToAction(nameof(FacilityController.Index));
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
    }
}
