using System;
using System.Text.RegularExpressions;
using DACN.Models;

namespace DACN.Services
{
    /// <summary>
    /// Gỡ / khôi phục đánh giá của khách. Chủ sân và Quản lý sân (trên cụm sân được giao) được gỡ; chỉ Chủ sân được khôi phục.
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

        public static void MarkDeleted(Review review, string deletedById, string? reason, DateTime utcNow)
        {
            review.DeletedAt = utcNow;
            review.DeletedById = deletedById;
            review.DeleteReason = NormalizeDeleteReason(reason);
        }

        public static void Restore(Review review)
        {
            review.DeletedAt = null;
            review.DeletedById = null;
            review.DeleteReason = null;
        }
    }
}
