using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.AspNetCore.Identity;

namespace DACN.Data
{
    public static class DbInitializer
    {
        // ===== 3 tài khoản demo chính: email ngắn, dễ nhớ khi demo / chấm bài (mật khẩu chung Password@123) =====
        public const string DemoPassword = "Password@123";
        /// <summary>Chủ sân (quyền cao nhất; hệ thống không có vai trò Admin riêng).</summary>
        public const string DemoOwnerEmail = "admin@gmail.com";
        public const string DemoManagerEmail = "quanly@gmail.com";
        public const string DemoCustomerEmail = "khach@gmail.com";

        /// <summary>Email trước đây của 3 tài khoản chính → email mới. Giữ nguyên Id, mật khẩu, ví, đơn đặt sân.</summary>
        public static readonly (string Old, string New)[] RenamedMainDemoAccounts =
        {
            ("owner@datsan247.vn", DemoOwnerEmail),
            ("quanly@datsan247.vn", DemoManagerEmail),
            ("customer@example.com", DemoCustomerEmail),
        };

        /// <summary>
        /// Các khách hàng mẫu khác (lịch sử đặt sân, viết đánh giá). Dùng tên miền example.com (dành riêng cho ví dụ,
        /// không có hộp thư thật).
        /// </summary>
        public static readonly string[] OtherDemoCustomerEmails =
        {
            "minhanh@example.com", "quanghuy@example.com", "thuha@example.com", "ducthang@example.com",
        };

        /// <summary>Email @gmail.com đời đầu của các khách hàng mẫu → @example.com (bước trung gian, trước khi đổi sang email mới).</summary>
        public static readonly (string Old, string New)[] RenamedDemoCustomers =
        {
            ("customer@gmail.com", "customer@example.com"),
            ("minhanh@gmail.com", "minhanh@example.com"),
            ("quanghuy@gmail.com", "quanghuy@example.com"),
            ("thuha@gmail.com", "thuha@example.com"),
            ("ducthang@gmail.com", "ducthang@example.com"),
        };

        /// <summary>Mọi email tài khoản demo, cũ lẫn mới (để khóa khi chạy thật và để không gửi email ra ngoài).</summary>
        public static readonly IReadOnlySet<string> AllDemoEmails = new HashSet<string>(
            new[] { "owner@sanbong.vn", "admin@sanbong.vn", "admin@datsan247.vn" }
                .Concat(RenamedMainDemoAccounts.SelectMany(r => new[] { r.Old, r.New }))
                .Concat(RenamedDemoCustomers.SelectMany(r => new[] { r.Old, r.New }))
                .Concat(OtherDemoCustomerEmails),
            StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Email của tài khoản demo không phải hộp thư của người dùng app: admin@gmail.com, khach@gmail.com... là hộp thư Gmail
        /// có thể thuộc về người khác. Email gửi cho các địa chỉ này chỉ được lưu trong hệ thống, không gửi qua SMTP.
        /// </summary>
        public static bool IsDemoMailbox(string? email) =>
            !string.IsNullOrWhiteSpace(email) && AllDemoEmails.Contains(email.Trim());

        /// <summary>
        /// Chuyển email tài khoản demo cũ sang email mới, giữ nguyên mật khẩu và dữ liệu. Các bước chạy nối tiếp nên database
        /// đời nào cũng về được email mới:
        /// - Đổi thương hiệu: @sanbong.vn → @datsan247.vn.
        /// - Khách hàng mẫu: @gmail.com → @example.com.
        /// - 3 tài khoản chính → admin@gmail.com / quanly@gmail.com / khach@gmail.com.
        /// </summary>
        public static async Task RenameLegacyDemoAccountsAsync(UserManager<ApplicationUser> userManager)
        {
            foreach (var prefix in new[] { "owner", "admin" }) // admin@ cũ sau đó được chuyển thành Quản lý sân mẫu (EnsureDemoManagerAsync)
            {
                await RenameDemoAccountAsync(userManager, $"{prefix}@sanbong.vn", $"{prefix}@datsan247.vn");
            }
            foreach (var (oldEmail, newEmail) in RenamedDemoCustomers.Concat(RenamedMainDemoAccounts))
            {
                await RenameDemoAccountAsync(userManager, oldEmail, newEmail);
            }
        }

        private static async Task RenameDemoAccountAsync(UserManager<ApplicationUser> userManager, string oldEmail, string newEmail)
        {
            var user = await userManager.FindByEmailAsync(oldEmail);
            if (user == null || await userManager.FindByEmailAsync(newEmail) != null) return;

            user.Email = newEmail;
            user.UserName = newEmail;
            await userManager.UpdateAsync(user); // tự cập nhật NormalizedEmail / NormalizedUserName
        }

        public static async Task SeedAsync(ApplicationDbContext context, UserManager<ApplicationUser> userManager)
        {
            await RenameLegacyDemoAccountsAsync(userManager);

            // Kiểm tra và seed CityProvinces nếu chưa có
            if (!context.CityProvinces.Any())
            {
                var hanoi = new CityProvince { Name = "Hà Nội" };
                var hcm = new CityProvince { Name = "TP. Hồ Chí Minh" };
                var danang = new CityProvince { Name = "Đà Nẵng" };
                var haiphong = new CityProvince { Name = "Hải Phòng" };
                var binhduong = new CityProvince { Name = "Bình Dương" };
                var cantho = new CityProvince { Name = "Cần Thơ" };

                context.CityProvinces.AddRange(hanoi, hcm, danang, haiphong, binhduong, cantho);
                await context.SaveChangesAsync();

                // Gán CityId cho các facility hiện có nếu chưa có
                var facs = context.Facilities.ToList();
                foreach (var f in facs)
                {
                    if (f.CityId == null)
                    {
                        if (f.Address.Contains("Hà Nội", StringComparison.OrdinalIgnoreCase))
                        {
                            f.CityId = hanoi.Id;
                            f.DistrictName = "Cầu Giấy";
                        }
                        else
                        {
                            f.CityId = hcm.Id;
                            f.DistrictName = "Quận 7";
                        }
                    }
                }
                await context.SaveChangesAsync();
            }

            // Kiểm tra nếu SportTypes đã có thì kiểm tra seed MatchPosts & Services
            if (context.SportTypes.Any())
            {
                if (!context.FacilityServices.Any())
                {
                    var fac1 = context.Facilities.FirstOrDefault();
                    var fac2 = context.Facilities.Skip(1).FirstOrDefault() ?? fac1;
                    if (fac1 != null)
                    {
                        context.FacilityServices.AddRange(
                            new FacilityService { FacilityId = fac1.Id, Name = "Nước khoáng Lavie 500ml", Price = 10000m, Unit = "Chai", IsActive = true },
                            new FacilityService { FacilityId = fac1.Id, Name = "Bộ áo pitch phân đội (7 áo)", Price = 30000m, Unit = "Bộ/Trận", IsActive = true },
                            new FacilityService { FacilityId = fac1.Id, Name = "Thuê bóng đá thi đấu FIFA", Price = 50000m, Unit = "Quả/Trận", IsActive = true }
                        );
                    }
                    if (fac2 != null)
                    {
                        context.FacilityServices.AddRange(
                            new FacilityService { FacilityId = fac2.Id, Name = "Thuê vợt Pickleball Carbon Pro", Price = 30000m, Unit = "Cây/Trận", IsActive = true },
                            new FacilityService { FacilityId = fac2.Id, Name = "Hộp bóng Pickleball thi đấu 3 quả", Price = 80000m, Unit = "Hộp", IsActive = true }
                        );
                    }
                    await context.SaveChangesAsync();
                }

                if (!context.Bookings.Any(b => b.PaymentStatus == PaymentStatus.Unpaid))
                {
                    var customerUser = await userManager.FindByIdAsync("demo-customer-id") ?? context.Users.FirstOrDefault();
                    var court2 = context.Courts.Skip(1).FirstOrDefault() ?? context.Courts.FirstOrDefault();
                    if (customerUser != null && court2 != null)
                    {
                        context.Bookings.Add(new Booking
                        {
                            CustomerId = customerUser.Id,
                            CourtId = court2.Id,
                            BookingDate = DateOnly.FromDateTime(DACN.Services.VnTime.Today.AddDays(1)),
                            StartTime = new TimeSpan(19, 0, 0),
                            EndTime = new TimeSpan(20, 0, 0),
                            TotalAmount = 250000m,
                            Status = BookingStatus.Pending,
                            PaymentStatus = PaymentStatus.Unpaid,
                            CreatedAt = DateTime.UtcNow
                        });
                        await context.SaveChangesAsync();
                    }
                }

                // Kèo gắn với đơn đặt sân phải diễn ra đúng ngày giờ của đơn.
                // Bản cũ có kèo mẫu lệch giờ với đơn mẫu (và còn bị dời ngày ở bước dưới): đưa về khớp với đơn.
                var mismatchedPosts = context.MatchPosts
                    .Where(p => p.BookingId != null)
                    .Select(p => new { Post = p, p.Booking })
                    .ToList()
                    .Where(x => x.Booking != null && (x.Post.MatchDate != x.Booking.BookingDate
                        || x.Post.StartTime != x.Booking.StartTime || x.Post.EndTime != x.Booking.EndTime))
                    .ToList();
                foreach (var x in mismatchedPosts)
                {
                    x.Post.MatchDate = x.Booking!.BookingDate;
                    x.Post.StartTime = x.Booking.StartTime;
                    x.Post.EndTime = x.Booking.EndTime;
                }
                if (mismatchedPosts.Count > 0) await context.SaveChangesAsync();

                // Dữ liệu demo: nếu mọi kèo đang mở đều đã qua ngày thì dời các kèo đó lên những ngày tới,
                // để trang Ghép đội không bị trống khi chạy lại project sau vài ngày.
                // Không dời kèo gắn với đơn đặt sân: ngày giờ của kèo đó phải giữ đúng theo đơn.
                var todayForPosts = DateOnly.FromDateTime(DACN.Services.VnTime.Today);
                if (context.MatchPosts.Any()
                    && !DACN.Services.MatchPostQueries.NotStarted(context.MatchPosts).Any(p => p.Status != MatchPostStatus.Cancelled))
                {
                    var stalePosts = context.MatchPosts
                        .Where(p => p.BookingId == null)
                        .Where(p => p.Status == MatchPostStatus.Open || p.Status == MatchPostStatus.Full)
                        .OrderBy(p => p.MatchDate)
                        .ToList();
                    for (int i = 0; i < stalePosts.Count; i++)
                        stalePosts[i].MatchDate = todayForPosts.AddDays(1 + i % 4);
                    if (stalePosts.Count > 0) await context.SaveChangesAsync();
                }

                if (!context.MatchPosts.Any())
                {
                    var existingCustomer = await userManager.FindByIdAsync("demo-customer-id") ?? context.Users.FirstOrDefault();
                    var existingOwner = await userManager.FindByIdAsync("demo-owner-id") ?? context.Users.FirstOrDefault();
                    var fb = context.SportTypes.FirstOrDefault(s => s.Name.Contains("Bóng đá")) ?? context.SportTypes.First();
                    var pb = context.SportTypes.FirstOrDefault(s => s.Name.Contains("Pickleball")) ?? context.SportTypes.First();
                    var bm = context.SportTypes.FirstOrDefault(s => s.Name.Contains("Cầu lông")) ?? context.SportTypes.First();
                    var fac1 = context.Facilities.FirstOrDefault() ?? new Facility { Name = "Sân Bóng Chảo Lửa Cầu Giấy", Address = "Hà Nội" };
                    var fac2 = context.Facilities.Skip(1).FirstOrDefault() ?? fac1;
                    var bk = context.Bookings.FirstOrDefault();

                    if (existingCustomer != null && existingOwner != null)
                    {
                        await SeedMatchPostsAsync(context, existingCustomer, existingOwner, fb, pb, bm, fac1, fac2, bk);
                    }
                }

                await EnsureDemoPricesAsync(context);
                await EnsureDemoManagerAsync(context, userManager);
                return;
            }

            // 1. Tạo Users mẫu
            var owner = new ApplicationUser
            {
                Id = "demo-owner-id",
                UserName = DemoOwnerEmail,
                Email = DemoOwnerEmail,
                FullName = "Nguyễn Văn Chủ Sân",
                PhoneNumber = "0901234567",
                Role = UserRole.Owner,
                CreatedAt = DateTime.UtcNow,
                EmailConfirmed = true
            };

            var customer = new ApplicationUser
            {
                Id = "demo-customer-id",
                UserName = DemoCustomerEmail,
                Email = DemoCustomerEmail,
                FullName = "Trần Đăng Khoa",
                PhoneNumber = "0987654321",
                Role = UserRole.Customer,
                CreatedAt = DateTime.UtcNow,
                EmailConfirmed = true
            };

            await userManager.CreateAsync(owner, DemoPassword);
            await userManager.CreateAsync(customer, DemoPassword);

            // 2. Tạo SportTypes mẫu
            var football = new SportType { Name = "Bóng đá mini", IconCss = "bi bi-dribbble" };
            var badminton = new SportType { Name = "Cầu lông", IconCss = "bi bi-lightning-charge" };
            var tennis = new SportType { Name = "Quần vợt / Tennis", IconCss = "bi bi-circle" };
            var pickleball = new SportType { Name = "Pickleball", IconCss = "bi bi-fire" };

            var sportTypes = new List<SportType> { football, badminton, tennis, pickleball };
            await context.SportTypes.AddRangeAsync(sportTypes);
            await context.SaveChangesAsync();

            // 3. Tạo Cụm sân mẫu (Facilities)
            var f1 = new Facility
            {
                ApprovalStatus = FacilityApprovalStatus.Approved, ApprovedAt = DateTime.UtcNow,
                OwnerId = owner.Id,
                Name = "Sân Bóng Đá Chảo Lửa Cầu Giấy",
                Address = "Số 18 Hoàng Quán Chi, Dịch Vọng Hậu, Cầu Giấy, Hà Nội",
                Latitude = 21.0315,
                Longitude = 105.7892,
                Description = "Mặt cỏ nhân tạo chuẩn FIFA, hệ thống đèn LED cao cấp, bãi đỗ xe ô tô và căng-tin rộng rãi.",
                OpeningTime = new TimeSpan(6, 0, 0),
                ClosingTime = new TimeSpan(23, 0, 0),
                SportTypeId = football.Id
            };

            var f2 = new Facility
            {
                ApprovalStatus = FacilityApprovalStatus.Approved, ApprovedAt = DateTime.UtcNow,
                OwnerId = owner.Id,
                Name = "CLB Pickleball & Tennis Star",
                Address = "120 Nguyễn Thị Thập, Phường Tân Hưng, Quận 7, TP.HCM",
                Latitude = 10.7412,
                Longitude = 106.7025,
                Description = "Cụm 6 sân pickleball có mái che chống nóng, sơn sàn acrylic tiêu chuẩn thi đấu quốc tế.",
                OpeningTime = new TimeSpan(5, 30, 0),
                ClosingTime = new TimeSpan(22, 30, 0),
                SportTypeId = pickleball.Id
            };

            await context.Facilities.AddRangeAsync(f1, f2);
            await context.SaveChangesAsync();

            // 4. Tạo Sân con (Courts)
            var c1 = new Court { FacilityId = f1.Id, Name = "Sân 5A (Cỏ nhân tạo)", CourtType = "Sân 5 người", IsActive = true };
            var c2 = new Court { FacilityId = f1.Id, Name = "Sân 5B (Cỏ nhân tạo)", CourtType = "Sân 5 người", IsActive = true };
            var c3 = new Court { FacilityId = f1.Id, Name = "Sân 7A (Sân lớn)", CourtType = "Sân 7 người", IsActive = true };

            var c4 = new Court { FacilityId = f2.Id, Name = "Sân Pickleball Pro 01", IsActive = true };
            var c5 = new Court { FacilityId = f2.Id, Name = "Sân Pickleball Pro 02", IsActive = true };

            await context.Courts.AddRangeAsync(c1, c2, c3, c4, c5);
            await context.SaveChangesAsync();

            // 5. Cấu hình bảng giá theo khung giờ (TimeSlots) cho Sân 5A
            var timeSlots = new List<TimeSlot>
            {
                // Khung sáng bình thường
                new TimeSlot { CourtId = c1.Id, StartTime = new TimeSpan(6, 0, 0), EndTime = new TimeSpan(16, 0, 0), Price = 180000m, IsPeakHour = false },
                // Khung giờ vàng / cao điểm chiều tối
                new TimeSlot { CourtId = c1.Id, StartTime = new TimeSpan(16, 0, 0), EndTime = new TimeSpan(20, 0, 0), Price = 300000m, IsPeakHour = true },
                // Khung đêm
                new TimeSlot { CourtId = c1.Id, StartTime = new TimeSpan(20, 0, 0), EndTime = new TimeSpan(23, 0, 0), Price = 220000m, IsPeakHour = false },

                // Pickleball
                new TimeSlot { CourtId = c4.Id, StartTime = new TimeSpan(6, 0, 0), EndTime = new TimeSpan(17, 0, 0), Price = 120000m, IsPeakHour = false },
                new TimeSlot { CourtId = c4.Id, StartTime = new TimeSpan(17, 0, 0), EndTime = new TimeSpan(22, 0, 0), Price = 200000m, IsPeakHour = true }
            };

            await context.TimeSlots.AddRangeAsync(timeSlots);
            await context.SaveChangesAsync();
            await EnsureDemoPricesAsync(context); // bảng giá cho các sân con còn lại (5B, 7A, Pickleball 02) và phủ kín giờ mở cửa

            // 6. Tạo 1 đơn đặt sân mẫu: tối mai 19:00–20:30 ở Sân 5A, kèo ghép đội mẫu bên dưới diễn ra đúng khung giờ này
            var sampleStart = new TimeSpan(19, 0, 0);
            var sampleEnd = new TimeSpan(20, 30, 0);
            var sampleBooking = new Booking
            {
                CustomerId = customer.Id,
                CourtId = c1.Id,
                BookingDate = DateOnly.FromDateTime(DACN.Services.VnTime.Today.AddDays(1)),
                StartTime = sampleStart,
                EndTime = sampleEnd,
                TotalAmount = Services.BookingRules.CalculatePrice(timeSlots.Where(s => s.CourtId == c1.Id), sampleStart, sampleEnd) ?? 0m,
                Status = BookingStatus.Confirmed,
                PaymentStatus = PaymentStatus.Paid,
                CreatedAt = DateTime.UtcNow
            };

            await context.Bookings.AddAsync(sampleBooking);
            await context.SaveChangesAsync();

            // 7. Tạo bài đăng Teamwork / Tìm kèo / Ghép đội mẫu
            await SeedMatchPostsAsync(context, customer, owner, football, pickleball, badminton, f1, f2, sampleBooking);

            // 8. Tài khoản Quản lý sân mẫu, được giao 2 cụm sân đầu tiên
            await EnsureDemoManagerAsync(context, userManager);
        }

        private const string LegacyAdminEmail = "admin@datsan247.vn";

        /// <summary>
        /// Tài khoản Quản lý sân mẫu (Development). Hệ thống không còn vai trò Admin:
        /// tài khoản admin@datsan247.vn cũ (nếu có) được chuyển thành Quản lý sân mẫu, giữ nguyên Id / mật khẩu / ví.
        /// Lúc vừa tạo / chuyển đổi thì giao sẵn toàn bộ cụm sân để demo (sau đó Chủ sân tự giao / bỏ giao, seeder không động vào nữa).
        /// </summary>
        private static (TimeSpan Start, TimeSpan End, decimal Price, bool Peak) P(double from, double to, decimal price, bool peak = false)
            => (TimeSpan.FromHours(from), TimeSpan.FromHours(to), price, peak);

        /// <summary>
        /// Bảng giá mẫu của các sân con thuộc 2 cụm sân demo đầu tiên. Hệ thống không còn giá mặc định
        /// (khung giờ chưa có giá thì không bán), nên dữ liệu mẫu phải khai đủ giá trong giờ mở cửa.
        /// </summary>
        private static readonly Dictionary<string, (TimeSpan Start, TimeSpan End, decimal Price, bool Peak)[]> DemoPriceTables = new()
        {
            ["Sân 5A (Cỏ nhân tạo)"] = new[] { P(6, 16, 180000m), P(16, 20, 300000m, true), P(20, 23, 220000m) },
            ["Sân 5B (Cỏ nhân tạo)"] = new[] { P(6, 16, 180000m), P(16, 20, 300000m, true), P(20, 23, 220000m) },
            ["Sân 7A (Sân lớn)"] = new[] { P(6, 16, 350000m), P(16, 20, 550000m, true), P(20, 23, 450000m) },
            ["Sân Pickleball Pro 01"] = new[] { P(5.5, 6, 120000m), P(6, 17, 120000m), P(17, 22, 200000m, true), P(22, 22.5, 200000m) },
            ["Sân Pickleball Pro 02"] = new[] { P(5.5, 6, 120000m), P(6, 17, 120000m), P(17, 22, 200000m, true), P(22, 22.5, 200000m) },
        };

        /// <summary>
        /// Bù bảng giá cho sân con demo (chỉ Development). Trước đây Sân 5B, 7A, Pickleball 02 không có khung giá mà dùng
        /// giá mặc định 200.000đ/giờ; sau khi bỏ giá mặc định thì các sân này không đặt được nữa. Chỉ thêm đoạn giờ chưa có
        /// khung giá nào phủ, không sửa giá Chủ sân đã nhập; chạy lại nhiều lần an toàn.
        /// </summary>
        public static async Task EnsureDemoPricesAsync(ApplicationDbContext context)
        {
            var demoFacilityNames = new[] { "Sân Bóng Đá Chảo Lửa Cầu Giấy", "CLB Pickleball & Tennis Star" };
            var names = DemoPriceTables.Keys.ToList();
            var courts = context.Courts
                .Where(c => names.Contains(c.Name) && c.Facility != null && demoFacilityNames.Contains(c.Facility.Name))
                .Select(c => new { c.Id, c.Name, Slots = c.TimeSlots.Select(t => new { t.StartTime, t.EndTime }).ToList() })
                .ToList();

            int added = 0;
            foreach (var court in courts)
            {
                foreach (var (start, end, price, peak) in DemoPriceTables[court.Name])
                {
                    if (court.Slots.Any(s => s.StartTime < end && s.EndTime > start)) continue;
                    context.TimeSlots.Add(new TimeSlot { CourtId = court.Id, StartTime = start, EndTime = end, Price = price, IsPeakHour = peak });
                    added++;
                }
            }
            if (added > 0) await context.SaveChangesAsync();
        }

        public static async Task EnsureDemoManagerAsync(ApplicationDbContext context, UserManager<ApplicationUser> userManager)
        {
            if (await userManager.FindByEmailAsync(DemoManagerEmail) != null) return; // đã có: Chủ sân tự quản lý tiếp

            ApplicationUser manager;
            var legacyAdmin = await userManager.FindByEmailAsync(LegacyAdminEmail);
            if (legacyAdmin != null)
            {
                legacyAdmin.Email = DemoManagerEmail;
                legacyAdmin.UserName = DemoManagerEmail;
                legacyAdmin.FullName = "Lê Văn Quản Lý";
                legacyAdmin.Role = UserRole.FacilityManager;
                await userManager.UpdateAsync(legacyAdmin);
                await userManager.UpdateSecurityStampAsync(legacyAdmin);
                manager = legacyAdmin;
            }
            else
            {
                manager = new ApplicationUser
                {
                    Id = "demo-manager-id",
                    UserName = DemoManagerEmail,
                    Email = DemoManagerEmail,
                    FullName = "Lê Văn Quản Lý",
                    PhoneNumber = "0999888777",
                    Role = UserRole.FacilityManager,
                    CreatedAt = DateTime.UtcNow,
                    EmailConfirmed = true
                };
                var created = await userManager.CreateAsync(manager, DemoPassword);
                if (!created.Succeeded) return;
            }

            var facilityIds = context.Facilities.OrderBy(f => f.Id).Select(f => f.Id).ToList();
            foreach (var id in facilityIds)
            {
                context.FacilityStaffs.Add(new FacilityStaff { FacilityId = id, UserId = manager.Id, AssignedAt = DateTime.UtcNow });
            }
            if (facilityIds.Count > 0) await context.SaveChangesAsync();
        }

        public static async Task SeedMatchPostsAsync(
            ApplicationDbContext context,
            ApplicationUser customer,
            ApplicationUser owner,
            SportType football,
            SportType pickleball,
            SportType badminton,
            Facility f1,
            Facility f2,
            Booking? sampleBooking)
        {
            if (context.MatchPosts.Any()) return;

            var tomorrow = DateOnly.FromDateTime(DACN.Services.VnTime.Today.AddDays(1));
            var weekend = DateOnly.FromDateTime(DACN.Services.VnTime.Today.AddDays(3));

            var post1 = new MatchPost
            {
                CreatorId = customer.Id,
                SportTypeId = football.Id,
                FacilityId = f1.Id,
                BookingId = sampleBooking?.Id,
                Title = "⚽ Kèo đá bóng sân 7 thiếu 2 chân cánh - Giao lưu vui vẻ",
                VenueName = f1.Name,
                VenueAddress = f1.Address,
                Description = "Đội mình lập nhóm đá dưỡng sinh thứ 5 hàng tuần, hiện đang có 5 người, cần tuyển thêm 2 bạn đá vị trí tiền vệ cánh hoặc thòng. Tinh thần fair-play, giao lưu bia bọt sau trận!",
                PostType = MatchPostType.FindTeammates,
                // Kèo gắn với đơn mẫu: ngày giờ phải trùng với đơn (hủy đơn thì kèo hủy theo)
                MatchDate = sampleBooking?.BookingDate ?? tomorrow,
                StartTime = sampleBooking?.StartTime ?? new TimeSpan(19, 0, 0),
                EndTime = sampleBooking?.EndTime ?? new TimeSpan(20, 30, 0),
                SkillLevel = MatchSkillLevel.Beginner,
                TotalSlots = 7,
                CurrentSlots = 5,
                CostPerPerson = 50000m,
                CostSharingNote = "Chia đều tiền sân 50k/người (đã bao gồm nước đá)",
                ContactPhone = "0987654321",
                Status = MatchPostStatus.Open,
                CreatedAt = DateTime.UtcNow.AddHours(-3)
            };

            var post2 = new MatchPost
            {
                CreatorId = customer.Id,
                SportTypeId = pickleball.Id,
                FacilityId = f2.Id,
                Title = "🏓 Tìm đôi nam/nữ giao lưu Pickleball cuối tuần cọ sát",
                VenueName = f2.Name,
                VenueAddress = f2.Address,
                Description = "Mình và bạn gái đánh DUPR tầm 3.0 - 3.5, muốn tìm 1 đôi nam nữ hoặc đôi nam cùng trình độ giao lưu 2 tiếng cuối tuần. Sân đẹp có mái che, quạt mát.",
                PostType = MatchPostType.FindOpponent,
                TeamName = "Team Pickle Chill",
                MatchDate = weekend,
                StartTime = new TimeSpan(17, 30, 0),
                EndTime = new TimeSpan(19, 30, 0),
                SkillLevel = MatchSkillLevel.Intermediate,
                TotalSlots = 4,
                CurrentSlots = 2,
                CostPerPerson = 60000m,
                CostSharingNote = "Kèo cưa đôi 50/50 tiền sân",
                ContactPhone = "0901234567",
                Status = MatchPostStatus.Open,
                CreatedAt = DateTime.UtcNow.AddHours(-1)
            };

            var post3 = new MatchPost
            {
                CreatorId = owner.Id,
                SportTypeId = badminton.Id,
                Title = "🏸 Tuyển 1 thành viên đánh đôi Cầu Lông chiều mai (16h - 18h)",
                VenueName = "Nhà thi đấu Cầu Giấy, Số 35 Trần Quý Kiên, Hà Nội",
                VenueAddress = "35 Trần Quý Kiên, Cầu Giấy, Hà Nội",
                Description = "Nhóm 3 người đang thiếu 1 bạn đánh đôi cho đủ 2 cặp. Trình độ trung bình, cầu lông Yonex chuẩn. Bạn nào rảnh tham gia cùng cho vui nhé!",
                PostType = MatchPostType.FindTeammates,
                MatchDate = tomorrow,
                StartTime = new TimeSpan(16, 0, 0),
                EndTime = new TimeSpan(18, 0, 0),
                SkillLevel = MatchSkillLevel.Intermediate,
                TotalSlots = 4,
                CurrentSlots = 3,
                CostPerPerson = 45000m,
                CostSharingNote = "Chia đều tiền sân + tiền cầu",
                ContactPhone = "0912345678",
                Status = MatchPostStatus.Open,
                CreatedAt = DateTime.UtcNow.AddMinutes(-40)
            };

            var post4 = new MatchPost
            {
                CreatorId = customer.Id,
                SportTypeId = football.Id,
                FacilityId = f1.Id,
                Title = "🔥 FC Anh Em tìm đối tác đá sân 7 tối thứ 6 - Cược nước ngọt",
                VenueName = f1.Name,
                VenueAddress = f1.Address,
                Description = "Đội mình toàn dân văn phòng U30, đá lành mạnh, không chặt chém, muốn tìm 1 đội đối tác đá cọ sát 90 phút. Sân đã bao trước, chia đôi chi phí.",
                PostType = MatchPostType.FindOpponent,
                TeamName = "FC Anh Em",
                MatchDate = tomorrow.AddDays(1),
                StartTime = new TimeSpan(20, 0, 0),
                EndTime = new TimeSpan(21, 30, 0),
                SkillLevel = MatchSkillLevel.Intermediate,
                TotalSlots = 14,
                CurrentSlots = 7,
                CostPerPerson = 50000m,
                CostSharingNote = "Cưa đôi tiền sân + cược két nước ngọt",
                ContactPhone = "0987654321",
                Status = MatchPostStatus.Open,
                CreatedAt = DateTime.UtcNow.AddHours(-5)
            };

            await context.MatchPosts.AddRangeAsync(post1, post2, post3, post4);
            await context.SaveChangesAsync();

            // Thêm 1 request mẫu
            var joinRequest = new MatchJoinRequest
            {
                MatchPostId = post1.Id,
                UserId = owner.Id,
                PreferredPosition = "Tiền vệ cánh phải",
                ContactPhone = "0901234567",
                Message = "Chào đội trưởng, mình đá cánh phải được 3 năm rồi, cho mình xin 1 slot nhé!",
                Status = JoinRequestStatus.Accepted,
                CreatedAt = DateTime.UtcNow.AddHours(-1)
            };

            await context.MatchJoinRequests.AddAsync(joinRequest);
            await context.SaveChangesAsync();
        }
    }
}
