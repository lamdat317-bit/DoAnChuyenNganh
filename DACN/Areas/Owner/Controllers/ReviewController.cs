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
    /// <summary>Đánh giá của khách: phản hồi, đề nghị gỡ, gỡ và khôi phục.</summary>
    public class ReviewController : FacilityAreaController
    {
        public ReviewController(IUnitOfWork unitOfWork, INotificationService notifications)
            : base(unitOfWork, notifications)
        {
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
            var removerIds = removed.Select(r => r.DeletedById).Concat(reviews.Select(r => r.RemovalRequestedById)).OfType<string>().Distinct().ToList();

            ViewBag.Facilities = facilities;
            ViewBag.SelectedFacilityId = facilityId;
            ViewBag.Tab = tab == "removed" ? "removed" : "visible";
            ViewBag.RemovedReviews = removed;
            ViewBag.RemoverNames = await _unitOfWork.Context.Users.AsNoTracking()
                .Where(u => removerIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName);
            ViewBag.CanRestore = IsOwner;
            // Đánh giá bị đề nghị gỡ lên đầu để Chủ sân không bỏ sót
            return View(reviews.OrderByDescending(r => r.RemovalRequestedAt != null).ToList());
        }

        /// <summary>
        /// Quản lý sân đề nghị gỡ một đánh giá. Đánh giá vẫn hiển thị cho tới khi Chủ sân đồng ý, nên người bị chấm điểm thấp
        /// không tự giấu được nhận xét về mình.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RequestReviewRemoval(int reviewId, string? reason, int? facilityId)
        {
            var review = await _unitOfWork.Reviews.Query().Include(r => r.Facility).FirstOrDefaultAsync(r => r.Id == reviewId);
            if (review?.Facility == null || !await CanManageFacilityAsync(review.FacilityId)) return DenyAccess();
            if (ReviewRules.DeleteReasonError(reason) is { } reasonError)
            {
                TempData["ErrorMessage"] = reasonError;
                return RedirectToAction(nameof(Reviews), new { facilityId });
            }

            ReviewRules.RequestRemoval(review, GetCurrentUserId(), reason, DateTime.UtcNow);
            await _unitOfWork.CompleteAsync();
            await _notifications.NotifyUserAsync(review.Facility.OwnerId,
                $"{CurrentUserName()} đề nghị gỡ một đánh giá {review.Rating}★ của {review.Facility.Name}",
                $"Lý do: {review.RemovalRequestReason}",
                $"/Owner/Facility/Reviews?facilityId={review.FacilityId}", "bi-flag", "amber");
            TempData["SuccessMessage"] = "Đã gửi đề nghị gỡ cho Chủ sân. Đánh giá vẫn hiển thị cho tới khi Chủ sân đồng ý.";
            return RedirectToAction(nameof(Reviews), new { facilityId });
        }

        /// <summary>Chủ sân giữ lại đánh giá mà Quản lý sân đề nghị gỡ.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> RejectReviewRemoval(int reviewId, int? facilityId)
        {
            var review = await _unitOfWork.Reviews.Query().Include(r => r.Facility)
                .FirstOrDefaultAsync(r => r.Id == reviewId && r.RemovalRequestedAt != null);
            if (review == null || !await CanManageFacilityAsync(review.FacilityId)) return DenyAccess();

            var requesterId = review.RemovalRequestedById;
            ReviewRules.ClearRemovalRequest(review);
            await _unitOfWork.CompleteAsync();
            if (requesterId != null && requesterId != GetCurrentUserId())
                await _notifications.NotifyUserAsync(requesterId, $"Chủ sân giữ lại đánh giá {review.Rating}★ của {review.Facility?.Name}",
                    "Đề nghị gỡ của bạn không được duyệt. Bạn có thể phản hồi công khai dưới đánh giá.",
                    $"/Owner/Facility/Reviews?facilityId={review.FacilityId}", "bi-star", "blue");
            TempData["SuccessMessage"] = "Đã giữ lại đánh giá.";
            return RedirectToAction(nameof(Reviews), new { facilityId });
        }

        /// <summary>Gỡ đánh giá (chỉ Chủ sân, bắt buộc lý do). Khách được báo kèm lý do, người đề nghị gỡ được báo kết quả.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> DeleteReview(int reviewId, string? reason, int? facilityId)
        {
            var review = await _unitOfWork.Reviews.Query()
                .Include(r => r.Facility)
                .FirstOrDefaultAsync(r => r.Id == reviewId);
            if (review == null || review.Facility == null || !await CanManageFacilityAsync(review.FacilityId)) return DenyAccess();

            if (ReviewRules.DeleteReasonError(reason) is { } reasonError)
            {
                TempData["ErrorMessage"] = reasonError;
                return RedirectToAction(nameof(Reviews), new { facilityId });
            }
            var requesterId = review.RemovalRequestedById;
            ReviewRules.MarkDeleted(review, GetCurrentUserId(), reason, DateTime.UtcNow);
            await _unitOfWork.CompleteAsync();

            var facilityName = review.Facility.Name;
            await _notifications.NotifyUserAsync(review.CustomerId,
                $"Đánh giá của bạn cho {facilityName} đã bị gỡ",
                $"Lý do: {review.DeleteReason}",
                "/Booking/MyBookings", "bi-star", "amber");

            if (requesterId != null && requesterId != GetCurrentUserId())
            {
                await _notifications.NotifyUserAsync(requesterId, $"Chủ sân đã gỡ đánh giá {review.Rating}★ của {facilityName}",
                    "Đề nghị gỡ của bạn đã được duyệt.",
                    $"/Owner/Facility/Reviews?tab=removed&facilityId={review.FacilityId}", "bi-trash", "green");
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
    }
}
