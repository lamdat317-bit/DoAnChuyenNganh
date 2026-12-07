using System.Security.Claims;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DACN.Services
{
    /// <summary>
    /// Tên vai trò dùng cho [Authorize(Roles = ...)]. Khớp với tên của enum <see cref="UserRole"/>.
    /// </summary>
    public static class AppRoles
    {
        /// <summary>Khách hàng.</summary>
        public const string Customer = nameof(UserRole.Customer);

        /// <summary>Quản lý sân: vận hành các cụm sân được giao.</summary>
        public const string Manager = nameof(UserRole.FacilityManager);

        /// <summary>Chủ sân: cấp cao nhất, toàn quyền hệ thống.</summary>
        public const string Owner = nameof(UserRole.Owner);

        /// <summary>Khu vận hành sân (/Owner): Quản lý sân và Chủ sân.</summary>
        public const string Staff = Manager + "," + Owner;

        public static string Label(UserRole role) => role switch
        {
            UserRole.Owner => "Chủ sân",
            UserRole.FacilityManager => "Quản lý sân",
            _ => "Khách hàng"
        };
    }

    /// <summary>
    /// Thêm claim vai trò (Role) và họ tên vào cookie đăng nhập, dựa trên cột ApplicationUser.Role.
    /// Nhờ đó có thể dùng [Authorize(Roles = "...")] và User.IsInRole(...) trong view.
    /// </summary>
    public class AppClaimsPrincipalFactory : UserClaimsPrincipalFactory<ApplicationUser>
    {
        public AppClaimsPrincipalFactory(UserManager<ApplicationUser> userManager, IOptions<IdentityOptions> optionsAccessor)
            : base(userManager, optionsAccessor)
        {
        }

        protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
        {
            var identity = await base.GenerateClaimsAsync(user);
            identity.AddClaim(new Claim(ClaimTypes.Role, user.Role.ToString()));
            identity.AddClaim(new Claim("FullName", user.FullName ?? string.Empty));
            return identity;
        }
    }
}
