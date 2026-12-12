using System;
using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models.Enums;
using DACN.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DACN.Areas.Admin.Controllers
{
    /// <summary>Chủ sân bật / tắt hiển thị công khai của cụm sân (cụm sân đang ẩn vẫn vận hành, đặt tại quầy được).</summary>
    [Area("Admin")]
    [Authorize(Roles = AppRoles.Owner)]
    public class FacilitiesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly INotificationService _notifications;

        public FacilitiesController(ApplicationDbContext context, INotificationService notifications)
        {
            _context = context;
            _notifications = notifications;
        }

        public async Task<IActionResult> Index(string? status)
        {
            var counts = await _context.Facilities.GroupBy(f => f.ApprovalStatus)
                .Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
            int pending = counts.FirstOrDefault(c => c.Key == FacilityApprovalStatus.Pending)?.Count ?? 0;
            int deletion = await _context.Facilities.CountAsync(f => f.DeletionRequestedAt != null);
            ViewBag.PendingCount = pending;
            ViewBag.DeletionCount = deletion;
            ViewBag.ApprovedCount = counts.FirstOrDefault(c => c.Key == FacilityApprovalStatus.Approved)?.Count ?? 0;
            ViewBag.RejectedCount = counts.FirstOrDefault(c => c.Key == FacilityApprovalStatus.Rejected)?.Count ?? 0;

            // Không chọn tab: mở tab đang có việc cần duyệt
            status ??= pending > 0 ? "pending" : deletion > 0 ? "deletion" : "all";

            var query = _context.Facilities.AsNoTracking()
                .Include(f => f.Owner)
                .Include(f => f.SportType)
                .Include(f => f.City)
                .Include(f => f.Courts)
                .AsQueryable();

            query = status switch
            {
                "approved" => query.Where(f => f.ApprovalStatus == FacilityApprovalStatus.Approved),
                "rejected" => query.Where(f => f.ApprovalStatus == FacilityApprovalStatus.Rejected),
                "pending" => query.Where(f => f.ApprovalStatus == FacilityApprovalStatus.Pending),
                "deletion" => query.Where(f => f.DeletionRequestedAt != null),
                _ => query
            };
            ViewBag.Status = status is "approved" or "rejected" or "pending" or "deletion" ? status : "all";

            var facilities = await query
                .OrderByDescending(f => f.DeletionRequestedAt != null)
                .ThenByDescending(f => f.ApprovalStatus == FacilityApprovalStatus.Pending)
                .ThenByDescending(f => f.Id)
                .ToListAsync();

            // Quản lý sân phụ trách (người đề xuất cụm sân mới cũng nằm ở đây) và người gửi yêu cầu xóa
            var ids = facilities.Select(f => f.Id).ToList();
            ViewBag.StaffNames = (await _context.FacilityStaffs.AsNoTracking()
                    .Where(s => ids.Contains(s.FacilityId))
                    .Select(s => new { s.FacilityId, s.User!.FullName })
                    .ToListAsync())
                .GroupBy(x => x.FacilityId)
                .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(x => x.FullName).OrderBy(n => n)));
            var requesterIds = facilities.Where(f => f.DeletionRequestedById != null).Select(f => f.DeletionRequestedById!).Distinct().ToList();
            ViewBag.RequesterNames = await _context.Users.AsNoTracking()
                .Where(u => requesterIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName);

            return View(facilities);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Review(int id, bool approve, string? note)
        {
            var facility = await _context.Facilities.FirstOrDefaultAsync(f => f.Id == id);
            if (facility == null)
            {
                TempData["ErrorMessage"] = "Cụm sân không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            if (!approve && string.IsNullOrWhiteSpace(note))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập lý do.";
                return RedirectToAction(nameof(Index));
            }
            if (note?.Trim().Length > 500)
            {
                TempData["ErrorMessage"] = "Lý do tối đa 500 ký tự.";
                return RedirectToAction(nameof(Index));
            }

            // Cụm sân mới do Quản lý sân thêm: duyệt / từ chối. Cụm sân đã duyệt: bật / tắt hiển thị.
            bool wasPending = facility.ApprovalStatus == FacilityApprovalStatus.Pending;
            facility.ApprovalStatus = approve ? FacilityApprovalStatus.Approved : FacilityApprovalStatus.Rejected;
            facility.ApprovalNote = approve ? null : note!.Trim();
            facility.ApprovedAt = approve ? DateTime.UtcNow : null;
            await _context.SaveChangesAsync();

            // Báo cho Chủ sân sở hữu (nếu không phải người vừa thao tác) và các Quản lý sân phụ trách cụm sân
            var actorId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var recipients = await _context.FacilityStaffs.Where(s => s.FacilityId == id).Select(s => s.UserId).ToListAsync();
            recipients.Add(facility.OwnerId);
            foreach (var userId in recipients.Distinct().Where(u => u != actorId))
            {
                await _notifications.NotifyUserAsync(userId,
                    approve
                        ? (wasPending ? $"Cụm sân \"{facility.Name}\" đã được Chủ sân duyệt" : $"Cụm sân \"{facility.Name}\" đã hiển thị công khai")
                        : (wasPending ? $"Cụm sân \"{facility.Name}\" không được duyệt" : $"Cụm sân \"{facility.Name}\" đã bị ẩn"),
                    approve ? "Khách đã thấy cụm sân và có thể đặt sân online." : $"Lý do: {facility.ApprovalNote}. Khách không thấy cụm sân này.",
                    "/Owner/Facility", approve ? "bi-patch-check" : "bi-eye-slash", approve ? "green" : "red");
            }

            TempData["SuccessMessage"] = approve
                ? (wasPending ? $"Đã duyệt cụm sân \"{facility.Name}\", khách đã thấy và đặt được." : $"Đã hiển thị công khai \"{facility.Name}\".")
                : (wasPending ? $"Đã từ chối cụm sân \"{facility.Name}\"." : $"Đã ẩn \"{facility.Name}\" khỏi khách.");

            // Ẩn cụm sân chỉ chặn đơn mới: khách đã đặt vẫn tới chơi, nên phải nhắc các đơn còn lại
            if (!approve)
            {
                var now = DateTime.Now;
                var today = DateOnly.FromDateTime(now);
                var upcoming = (await _context.Bookings.AsNoTracking()
                        .Where(BookingRules.IsActive(BookingRules.HoldThreshold(DateTime.UtcNow)))
                        .Where(b => b.Court!.FacilityId == id && b.Status != BookingStatus.Completed && b.BookingDate >= today)
                        .OrderBy(b => b.BookingDate).ThenBy(b => b.StartTime)
                        .ToListAsync())
                    .Where(b => BookingRules.EndsAt(b) > now).ToList();
                if (upcoming.Count > 0)
                {
                    var sample = string.Join(", ", upcoming.Take(5).Select(b => $"#BK-{b.Id} ({b.BookingDate:dd/MM} {BookingRules.Hm(b.StartTime)})"));
                    TempData["WarningMessage"] = $"Cụm sân \"{facility.Name}\" vẫn còn {upcoming.Count} đơn sắp tới: {sample}{(upcoming.Count > 5 ? "…" : "")}. Các đơn này vẫn có hiệu lực. Nếu sân đóng cửa, hãy hủy đơn ở trang Đơn đặt sân để khách được hoàn tiền.";
                }
            }
            return RedirectToAction(nameof(Index));
        }

        // Không có trang Hộp thư trên web: email (kể cả gửi lỗi) được ghi vào bảng EmailMessages trong database.
    }
}
