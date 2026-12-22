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
    /// <summary>Ảnh cụm sân.</summary>
    public class FacilityPhotoController : FacilityAreaController
    {
        public FacilityPhotoController(IUnitOfWork unitOfWork, INotificationService notifications)
            : base(unitOfWork, notifications)
        {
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
    }
}
