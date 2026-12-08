using DACN.Models;
using DACN.Models.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DACN.Data
{
    /// <summary>
    /// Dữ liệu khởi tạo khi chạy THẬT (không phải Development): chỉ tạo danh mục cần thiết và 1 tài khoản Chủ sân
    /// (cấp cao nhất) lấy từ cấu hình. Không tạo tài khoản mẫu có mật khẩu mặc định, không tạo sân / đơn mẫu.
    ///
    /// Cấu hình Chủ sân (appsettings.Production.json, biến môi trường hoặc user-secrets):
    ///   "Seed": { "OwnerEmail": "...", "OwnerPassword": "..." }
    ///   hoặc biến môi trường Seed__OwnerEmail / Seed__OwnerPassword
    ///   (vẫn nhận tên cũ Seed:AdminEmail / Seed:AdminPassword)
    /// </summary>
    public static class ProductionSeeder
    {
        private const string DemoPassword = "Password@123";
        // Tài khoản mẫu cần khóa nếu database dev bị chép lên máy chủ thật (gồm cả email khách mẫu cũ @gmail.com và mới @example.com)
        private static readonly string[] DemoEmails = new[] { "admin@datsan247.vn", "owner@datsan247.vn", DbInitializer.DemoManagerEmail }
            .Concat(DbInitializer.RenamedDemoCustomers.SelectMany(r => new[] { r.Old, r.New }))
            .ToArray();

        public static async Task SeedAsync(ApplicationDbContext context, UserManager<ApplicationUser> userManager,
            IConfiguration config, ILogger logger)
        {
            if (!await context.CityProvinces.AnyAsync())
            {
                context.CityProvinces.AddRange(new[] { "Hà Nội", "TP. Hồ Chí Minh", "Đà Nẵng", "Hải Phòng", "Bình Dương", "Cần Thơ" }
                    .Select(n => new CityProvince { Name = n }));
                await context.SaveChangesAsync();
            }

            if (!await context.SportTypes.AnyAsync())
            {
                context.SportTypes.AddRange(
                    new SportType { Name = "Bóng đá mini", IconCss = "bi bi-dribbble" },
                    new SportType { Name = "Cầu lông", IconCss = "bi bi-lightning-charge" },
                    new SportType { Name = "Quần vợt / Tennis", IconCss = "bi bi-circle" },
                    new SportType { Name = "Pickleball", IconCss = "bi bi-fire" });
                await context.SaveChangesAsync();
            }

            // Database chép từ máy dev sang: khóa các tài khoản mẫu còn dùng mật khẩu mặc định
            foreach (var email in DemoEmails)
            {
                var demo = await userManager.FindByEmailAsync(email);
                if (demo == null || !await userManager.CheckPasswordAsync(demo, DemoPassword)) continue;
                await userManager.SetLockoutEnabledAsync(demo, true);
                await userManager.SetLockoutEndDateAsync(demo, DateTimeOffset.MaxValue);
                logger.LogWarning("Đã khóa tài khoản mẫu {Email} vì vẫn dùng mật khẩu mặc định. Đổi mật khẩu rồi mở khóa nếu muốn dùng.", email);
            }

            var now = DateTimeOffset.UtcNow;
            if (await context.Users.AnyAsync(u => u.Role == UserRole.Owner && (u.LockoutEnd == null || u.LockoutEnd < now)))
                return;

            var ownerEmail = (config["Seed:OwnerEmail"] ?? config["Seed:AdminEmail"])?.Trim();
            var ownerPassword = config["Seed:OwnerPassword"] ?? config["Seed:AdminPassword"];
            if (string.IsNullOrEmpty(ownerEmail) || string.IsNullOrEmpty(ownerPassword))
            {
                logger.LogWarning("Chưa có tài khoản Chủ sân. Hãy cấu hình Seed:OwnerEmail và Seed:OwnerPassword rồi khởi động lại.");
                return;
            }

            var owner = new ApplicationUser
            {
                UserName = ownerEmail,
                Email = ownerEmail,
                FullName = "Chủ Sân",
                Role = UserRole.Owner,
                CreatedAt = DateTime.UtcNow,
                EmailConfirmed = true
            };
            var result = await userManager.CreateAsync(owner, ownerPassword);
            if (result.Succeeded)
                logger.LogInformation("Đã tạo tài khoản Chủ sân {Email} từ cấu hình.", ownerEmail);
            else
                logger.LogWarning("Không tạo được Chủ sân {Email}: {Errors}", ownerEmail, string.Join("; ", result.Errors.Select(e => e.Description)));
        }
    }
}
