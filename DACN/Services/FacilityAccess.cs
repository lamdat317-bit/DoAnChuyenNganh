using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    /// <summary>
    /// Quy tắc ai được vận hành cụm sân nào:
    /// - Chủ sân: tất cả cụm sân.
    /// - Quản lý sân: chỉ các cụm sân được Chủ sân giao (bảng FacilityStaffs).
    /// - Khách hàng: không có.
    /// </summary>
    public static class FacilityAccess
    {
        /// <summary>Lọc các cụm sân mà người dùng được vận hành.</summary>
        public static IQueryable<Facility> OperableBy(this IQueryable<Facility> facilities, string userId, UserRole? role) => role switch
        {
            UserRole.Owner => facilities,
            UserRole.FacilityManager => facilities.Where(f => f.Staff.Any(s => s.UserId == userId)),
            _ => facilities.Where(f => false)
        };

        /// <summary>Vai trò hiện tại của tài khoản (đọc từ DB, dùng trong service không có ClaimsPrincipal).</summary>
        public static Task<UserRole?> RoleOfAsync(ApplicationDbContext db, string userId)
            => db.Users.Where(u => u.Id == userId).Select(u => (UserRole?)u.Role).FirstOrDefaultAsync();

        /// <summary>Người dùng có được vận hành cụm sân này không (Chủ sân, hoặc Quản lý sân được giao).</summary>
        public static async Task<bool> CanOperateAsync(ApplicationDbContext db, string userId, int facilityId)
        {
            if (string.IsNullOrEmpty(userId)) return false;
            var role = await RoleOfAsync(db, userId);
            return role switch
            {
                UserRole.Owner => true,
                UserRole.FacilityManager => await db.FacilityStaffs.AnyAsync(s => s.FacilityId == facilityId && s.UserId == userId),
                _ => false
            };
        }
    }
}
