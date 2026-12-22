using System;
using System.Text.RegularExpressions;
using DACN.Models;

namespace DACN.Services
{
    /// <summary>
    /// Gỡ / khôi phục đánh giá của khách. Chỉ Chủ sân được gỡ và khôi phục, gỡ phải có lý do. Quản lý sân (trên cụm sân được giao)
    /// chỉ gửi đề nghị gỡ kèm lý do; đánh giá vẫn hiển thị cho tới khi Chủ sân đồng ý.
    /// Gỡ là "xóa mềm": đánh giá bị ẩn khỏi mọi trang nhưng vẫn còn trong database, nên khách không đăng lại được cho cùng đơn.
    /// </summary>
    public static class ReviewRules
    {
        public const int DeleteReasonMaxLength = 300;

        /// <summary>Lý do gỡ: bỏ khoảng trắng thừa, để trống thì null, dài quá thì cắt bớt.</summary>
        public static string? NormalizeDeleteReason(string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return null;
            var text = Regex.Replace(reason.Trim(), @"\s+", " ");
            return text.Length <= DeleteReasonMaxLength ? text : text[..DeleteReasonMaxLength].TrimEnd();
        }

        public const int DeleteReasonMinLength = 5;

        /// <summary>Lỗi của lý do gỡ; null nếu hợp lệ. Lý do được gửi cho khách nên không được để trống.</summary>
        public static string? DeleteReasonError(string? reason) =>
            NormalizeDeleteReason(reason) is { Length: >= DeleteReasonMinLength } ? null
                : $"Vui lòng ghi lý do gỡ đánh giá (ít nhất {DeleteReasonMinLength} ký tự). Lý do được gửi cho khách.";

        /// <summary>Quản lý sân đề nghị gỡ: chưa ẩn đánh giá, chỉ đưa vào danh sách chờ Chủ sân quyết định.</summary>
        public static void RequestRemoval(Review review, string requestedById, string? reason, DateTime utcNow)
        {
            review.RemovalRequestedAt = utcNow;
            review.RemovalRequestedById = requestedById;
            review.RemovalRequestReason = NormalizeDeleteReason(reason);
        }

        public static void ClearRemovalRequest(Review review)
        {
            review.RemovalRequestedAt = null;
            review.RemovalRequestedById = null;
            review.RemovalRequestReason = null;
        }

        public static void MarkDeleted(Review review, string deletedById, string? reason, DateTime utcNow)
        {
            review.DeletedAt = utcNow;
            review.DeletedById = deletedById;
            review.DeleteReason = NormalizeDeleteReason(reason);
            ClearRemovalRequest(review);
        }

        public static void Restore(Review review)
        {
            review.DeletedAt = null;
            review.DeletedById = null;
            review.DeleteReason = null;
        }
    }
}
