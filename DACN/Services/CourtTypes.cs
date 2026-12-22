using System;
using System.Text.RegularExpressions;

namespace DACN.Services
{
    /// <summary>
    /// Loại sân con. Dùng để không tự chuyển khách sang sân khác cỡ khi bảo trì:
    /// đội đặt sân 7 người mà bị chuyển sang sân 5 người thì không chơi được dù sân đó đang trống.
    /// </summary>
    public static class CourtTypes
    {
        public const string Default = "Tiêu chuẩn";
        public const int MaxLength = 50;

        /// <summary>Các loại gợi ý trên form; nhân viên nhập được loại khác.</summary>
        public static readonly string[] Suggestions = { Default, "Sân 5 người", "Sân 7 người", "Sân 11 người", "Sân đơn", "Sân đôi", "VIP" };

        /// <summary>Bỏ khoảng trắng thừa; để trống thì là <see cref="Default"/>.</summary>
        public static string Normalize(string? type)
        {
            if (string.IsNullOrWhiteSpace(type)) return Default;
            var text = Regex.Replace(type.Trim(), @"\s+", " ");
            return text.Length <= MaxLength ? text : text[..MaxLength].TrimEnd();
        }

        public static bool Same(string? a, string? b) =>
            string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Đoán loại sân từ tên ("Sân 5A" → sân 5 người), dùng cho dữ liệu mẫu. Cùng quy tắc với câu lệnh trong migration OperationsFixes.
        /// </summary>
        public static string FromName(string courtName, bool isFootball) =>
            courtName.Contains("VIP", StringComparison.OrdinalIgnoreCase) ? "VIP"
            : isFootball && courtName.StartsWith("Sân 5", StringComparison.OrdinalIgnoreCase) ? "Sân 5 người"
            : isFootball && courtName.StartsWith("Sân 7", StringComparison.OrdinalIgnoreCase) ? "Sân 7 người"
            : Default;
    }
}
