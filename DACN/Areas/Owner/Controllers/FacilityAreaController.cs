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
    /// Phần chung của các controller vận hành sân. Quản lý sân chỉ thấy các cụm sân được giao; Chủ sân thấy tất cả.
    /// Các lớp con đều mang tên controller "Facility" khi định tuyến (xem <see cref="ControllerRouteNameAttribute"/>), nên đường dẫn
    /// /Owner/Facility/... và thư mục Views/Facility dùng chung, dù mã nguồn được chia theo từng nhóm chức năng.
    /// Chức năng chỉ dành cho Chủ sân được đánh dấu [Authorize(Roles = AppRoles.Owner)].
    /// </summary>
    [Area("Owner")]
    [Authorize(Roles = AppRoles.Staff)]
    [ControllerRouteName("Facility")]
    public abstract class FacilityAreaController : Controller
    {
        protected readonly IUnitOfWork _unitOfWork;
        protected readonly INotificationService _notifications;

        protected FacilityAreaController(IUnitOfWork unitOfWork, INotificationService notifications)
        {
            _unitOfWork = unitOfWork;
            _notifications = notifications;
        }

        protected string GetCurrentUserId()
        {
            return User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        }

        protected bool IsOwner => User.IsInRole(AppRoles.Owner);

        /// <summary>Đơn giá sân / dịch vụ tối đa: đủ cho mọi sân thật, chặn nhập nhầm thừa số 0.</summary>
        protected const decimal MaxPrice = 100_000_000m;

        protected string CurrentUserName() => User.FindFirstValue("FullName") is { Length: > 0 } n ? n : (User.Identity?.Name ?? "Quản lý sân");

        /// <summary>Quay về trang gửi yêu cầu (vd trang Duyệt cụm sân của Hệ thống), mặc định trang Cụm sân.</summary>
        protected IActionResult BackTo(string? returnUrl)
            => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(FacilityController.Index));

        /// <summary>Các cụm sân mà người dùng hiện tại được phép vận hành (Chủ sân: tất cả, Quản lý sân: cụm được giao).</summary>
        protected IQueryable<Facility> ManagedFacilities()
            => _unitOfWork.Facilities.Query().OperableBy(GetCurrentUserId(), IsOwner ? UserRole.Owner : UserRole.FacilityManager);

        protected Task<bool> CanManageFacilityAsync(int facilityId)
            => ManagedFacilities().AnyAsync(f => f.Id == facilityId);

        protected Task<bool> CanManageCourtAsync(int courtId)
            => ManagedFacilities().AnyAsync(f => f.Courts.Any(c => c.Id == courtId));

        protected IActionResult DenyAccess()
        {
            TempData["ErrorMessage"] = "Bạn không có quyền quản lý cụm sân / sân con này.";
            return RedirectToAction(nameof(FacilityController.Index));
        }

        /// <summary>
        /// Đọc khoảng giờ từ ô nhập giờ của trình duyệt. Ô type="time" không nhập được 24:00,
        /// nên giờ kết thúc 00:00 (khi giờ bắt đầu khác 00:00) được hiểu là nửa đêm cuối ngày.
        /// </summary>
        protected static bool TryParseRange(string? startText, string? endText, out TimeSpan start, out TimeSpan end)
        {
            end = default;
            if (!BookingRules.TryParseHm(startText, out start) || !BookingRules.TryParseHm(endText, out end)) return false;
            if (end == TimeSpan.Zero && start > TimeSpan.Zero) end = BookingRules.EndOfDay;
            return true;
        }

        // ===== Ảnh cụm sân (chủ sân tải ảnh thật lên) =====
        protected const int MaxPhotosPerFacility = 12;
        protected const long MaxPhotoBytes = 5 * 1024 * 1024;

        /// <summary>Nhận diện định dạng ảnh theo chữ ký file (không tin phần mở rộng / Content-Type do trình duyệt gửi).</summary>
        protected static string? DetectImageType(byte[] b)
        {
            if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
            if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
                && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
            return null;
        }

        /// <summary>Lưu ảnh tải lên cho cụm sân (kiểm tra số lượng, dung lượng, định dạng). Ảnh đầu tiên thành ảnh bìa nếu chưa có.</summary>
        protected async Task<(int Added, List<string> Skipped)> SavePhotosAsync(int facilityId, IEnumerable<IFormFile> files)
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

        /// <summary>Quay lại trang trước (giữ bộ lọc) nếu là link nội bộ, không thì về action mặc định.</summary>
        protected IActionResult BackToReferer(string fallbackAction)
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
