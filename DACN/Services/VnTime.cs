using System;

namespace DACN.Services
{
    /// <summary>
    /// Giờ Việt Nam (UTC+7) dùng cho mọi quy tắc nghiệp vụ, không phụ thuộc múi giờ của máy chủ.
    /// Quy ước lưu trữ:
    /// - Ngày giờ chơi (BookingDate + StartTime/EndTime, lịch bảo trì, giờ kèo) là giờ Việt Nam.
    /// - Mốc hệ thống (CreatedAt, PaidAt, CancelledAt, CheckedInAt...) là UTC.
    /// Đổi qua lại giữa hai loại chỉ bằng <see cref="FromUtc"/> / <see cref="ToUtc"/>, không dùng
    /// DateTime.Now, ToLocalTime() hay ToUniversalTime() (các hàm này theo múi giờ của máy chủ:
    /// đưa lên máy chủ đặt giờ UTC như Azure, Docker là lệch 7 tiếng).
    /// </summary>
    public static class VnTime
    {
        /// <summary>Múi giờ Việt Nam: tên Windows trên Windows, tên IANA trên Linux / macOS.</summary>
        public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(
            OperatingSystem.IsWindows() ? "SE Asia Standard Time" : "Asia/Ho_Chi_Minh");

        /// <summary>Bây giờ theo giờ Việt Nam.</summary>
        public static DateTime Now => FromUtc(DateTime.UtcNow);

        /// <summary>Hôm nay theo giờ Việt Nam (00:00).</summary>
        public static DateTime Today => Now.Date;

        /// <summary>Ngày hôm nay theo giờ Việt Nam.</summary>
        public static DateOnly TodayDate => DateOnly.FromDateTime(Now);

        /// <summary>Bây giờ theo giờ Việt Nam, lấy từ <see cref="TimeProvider"/> (kiểm thử truyền đồng hồ giả).</summary>
        public static DateTime NowFrom(TimeProvider clock) => FromUtc(clock.GetUtcNow().UtcDateTime);

        /// <summary>Đổi mốc UTC (đọc từ database) sang giờ Việt Nam để hiển thị hoặc so với giờ chơi.</summary>
        public static DateTime FromUtc(DateTime utc) =>
            DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone), DateTimeKind.Unspecified);

        public static DateTime? FromUtc(DateTime? utc) => utc.HasValue ? FromUtc(utc.Value) : null;

        /// <summary>Đổi giờ Việt Nam sang UTC (để so với CreatedAt, PaidAt...).</summary>
        public static DateTime ToUtc(DateTime vnTime) =>
            TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(vnTime, DateTimeKind.Unspecified), Zone);
    }
}
