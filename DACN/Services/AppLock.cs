using System.Threading.Tasks;
using DACN.Data;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    /// <summary>
    /// Khóa theo tên của SQL Server (sp_getapplock), giữ tới khi transaction hiện tại kết thúc.
    /// Dùng khi quy tắc phải đếm trên nhiều dòng (số lượt giữ chỗ của 1 khách, kèo trùng giờ của 1 người chơi):
    /// các yêu cầu cùng tên khóa phải xếp hàng nên lượt sau luôn đếm được kết quả của lượt trước.
    /// </summary>
    public static class AppLock
    {
        private const int TimeoutMs = 15000;

        /// <summary>
        /// Khóa lịch đặt của 1 cụm sân trong 1 ngày. Mọi thao tác thêm đơn vào một khung giờ (đặt online, đặt tại quầy,
        /// chuyển sân) đều lấy chung khóa này rồi mới kiểm tra trùng lịch, nên hai thao tác cùng lúc không chen vào cùng một chỗ.
        /// </summary>
        public static string BookingDay(int facilityId, System.DateOnly date) => $"booking-day:{facilityId}:{date:yyyyMMdd}";

        public static Task AcquireAsync(ApplicationDbContext db, string resource) =>
            db.Database.ExecuteSqlInterpolatedAsync($@"
DECLARE @r int;
EXEC @r = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = {TimeoutMs};
IF @r < 0 THROW 50001, N'Không lấy được khóa, vui lòng thử lại.', 1;");
    }
}
