using System.Security.Claims;
using System.Threading.RateLimiting;
using DACN.Controllers;
using DACN.Data;
using DACN.Models;
using DACN.Repositories;
using DACN.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

// Định dạng số kiểu Việt Nam cho tiền: 180.000đ (dấu chấm ngăn cách hàng nghìn).
// Giữ dấu chấm cho phần thập phân như cũ để không ảnh hưởng tọa độ GPS / ô nhập số.
var appCulture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.GetCultureInfo("en-US").Clone();
appCulture.NumberFormat.NumberGroupSeparator = ".";
appCulture.NumberFormat.CurrencyGroupSeparator = ".";
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = appCulture;
System.Globalization.CultureInfo.CurrentCulture = appCulture;

var builder = WebApplication.CreateBuilder(args);

// Cấu hình gửi email thật (Gmail SMTP...) đặt trong smtp.local.json (sửa trực tiếp file, trang cấu hình trên web đã tắt).
// File nằm trong .gitignore (chứa mật khẩu ứng dụng) và được nạp sau cùng nên ghi đè mục "Smtp" của appsettings.json.
builder.Configuration.AddJsonFile(SmtpSettingsStore.FileName, optional: true, reloadOnChange: true);

// 1. Cấu hình Database Connection & Entity Framework Core
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") 
    ?? "Server=(localdb)\\mssqllocaldb;Database=SportBookingDb;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True";

// Ghi rõ kiểu truy vấn mặc định (SingleQuery, như trước) để EF không cảnh báo mỗi lần Include nhiều danh sách.
// Truy vấn nào nặng thì tự gọi .AsSplitQuery() (đã dùng ở FacilityService, SportAssistant).
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(connectionString,
        sql => sql.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery)));

// 2. Cấu hình ASP.NET Core Identity
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    // Mật khẩu tối thiểu 8 ký tự, có chữ hoa, chữ thường và chữ số (mật khẩu demo Password@123 đạt yêu cầu).
    // Chỉ áp dụng khi tạo tài khoản / đổi mật khẩu; tài khoản cũ vẫn đăng nhập bằng mật khẩu cũ.
    options.Password.RequiredLength = 8;
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = false;

    // Chống dò mật khẩu: sai 5 lần liên tiếp thì tạm khóa đăng nhập 5 phút
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    options.Lockout.AllowedForNewUsers = true;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddErrorDescriber<VietnameseIdentityErrorDescriber>()
.AddDefaultTokenProviders()
.AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();

// Đường dẫn đăng nhập / từ chối truy cập khi chưa đủ quyền
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromDays(7);
    options.SlidingExpiration = true;
});

// Cookie cũ (tạo trước khi có claim Role) sẽ được kiểm tra lại ngay để nhận quyền mới
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.FromMinutes(1);
});

// 3. Đăng ký Dependency Injection theo kiến trúc Repository Pattern & Services
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IBookingRepository, BookingRepository>();
builder.Services.AddScoped(typeof(IRepository<>), typeof(Repository<>));

builder.Services.AddScoped<IBookingService, BookingService>();
builder.Services.AddScoped<IFacilityService, DACN.Services.FacilityService>();
// Bảo trì sân con + chuyển đơn sang sân con khác
builder.Services.AddScoped<ICourtOperationsService, CourtOperationsService>();
builder.Services.AddScoped<IMatchmakingService, MatchmakingService>();
// Tin nhắn nội bộ Chủ sân <-> Quản lý sân
builder.Services.AddScoped<IMessageService, MessageService>();

// Ngân hàng ảo: ví người dùng, chuyển tiền có khóa dòng + transaction
builder.Services.AddScoped<IBankService, BankService>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddScoped<IWithdrawalService, WithdrawalService>();
// Rút tiền: tự chuyển khoản qua cổng chi. Hiện dùng cổng MÔ PHỎNG (không có tiền thật); nối cổng thật thì đổi SimulatedPayoutGateway
builder.Services.Configure<DACN.Services.Payout.PayoutOptions>(builder.Configuration.GetSection(DACN.Services.Payout.PayoutOptions.SectionName));
builder.Services.AddSingleton<DACN.Services.Payout.IPayoutGateway, DACN.Services.Payout.SimulatedPayoutGateway>();
builder.Services.AddHostedService<DACN.Services.Payout.PayoutWorker>();
builder.Services.AddMemoryCache(); // lịch sử hội thoại / tạm dừng gọi Gemini của trợ lý chat
builder.Services.AddSingleton(TimeProvider.System);

// Nạp tiền vào ví qua cổng VNPay (sandbox: thẻ test, tiền giả). TmnCode / HashSecret đặt bằng user-secrets, xem README
builder.Services.Configure<DACN.Services.VnPay.VnPayOptions>(builder.Configuration.GetSection(DACN.Services.VnPay.VnPayOptions.SectionName));
builder.Services.AddScoped<DACN.Services.VnPay.IVnPayService, DACN.Services.VnPay.VnPayService>();
builder.Services.AddHttpClient(DACN.Services.VnPay.VnPayService.HttpClientName, c =>
{
    c.Timeout = TimeSpan.FromSeconds(15);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("DatSan247/1.0"); // máy chủ VNPay trả 403 nếu thiếu User-Agent
});
// Job nền: hỏi lại VNPay các lần nạp chưa có kết quả (khách đóng tab trước khi quay về app)
builder.Services.AddHostedService<DACN.Services.VnPay.VnPayReconcileWorker>();

// Trợ lý đặt sân trong khung chat: trợ lý offline trả lời bằng dữ liệu thật trong DB,
// có Gemini API key (mục "Gemini", đặt key bằng user-secrets) thì Gemini hiểu câu hỏi và trả lời tự nhiên dựa trên dữ liệu đó
builder.Services.AddScoped<DACN.Services.Assistant.ISportAssistant, DACN.Services.Assistant.SportAssistant>();
builder.Services.Configure<DACN.Services.Assistant.GeminiOptions>(builder.Configuration.GetSection(DACN.Services.Assistant.GeminiOptions.SectionName));
builder.Services.AddHttpClient(DACN.Services.Assistant.GeminiAssistant.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddScoped<DACN.Services.Assistant.GeminiAssistant>();

// Thông báo (trong app + email SMTP cho khách) và vòng đời đơn (tự hoàn thành, nhắc lịch)
builder.Services.AddScoped<IAppEmailSender, SmtpEmailSender>();
builder.Services.AddSingleton<SmtpSettingsStore>();
// Email thông báo được gửi ở job nền: máy chủ mail chậm / treo không làm đứng trang web và job nhả sân
builder.Services.AddSingleton<EmailQueue>();
builder.Services.AddHostedService<EmailQueueWorker>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<BookingLifecycleService>();

// Link đặt lại mật khẩu có hiệu lực 2 giờ
builder.Services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(2));

// Job nền: hủy giữ chỗ quá hạn, tự hoàn thành đơn đã chơi, nhắc lịch trước giờ chơi
builder.Services.AddHostedService<ExpiredBookingCleanupService>();

// Job nền: tự đổi địa chỉ cụm sân sang tọa độ GPS (OpenStreetMap Nominatim) để hiện ghim trên bản đồ Tìm sân
builder.Services.AddHttpClient(FacilityGeocodingService.HttpClientName, c =>
{
    c.BaseAddress = new Uri("https://nominatim.openstreetmap.org/");
    c.Timeout = TimeSpan.FromSeconds(10);
    // Nominatim yêu cầu User-Agent nhận diện ứng dụng
    c.DefaultRequestHeaders.UserAgent.ParseAdd("DatSan247/1.0 (facility-map)");
});
builder.Services.AddHostedService<FacilityGeocodingService>();

// 4. Thêm MVC Controllers & Views
builder.Services.AddControllersWithViews();

// Khung chat mở cho cả khách chưa đăng nhập và mỗi câu hỏi có thể gọi Gemini: giới hạn số câu mỗi phút theo tài khoản / địa chỉ IP
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(AiChatController.RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = AiChatController.MaxQuestionsPerMinute, Window = TimeSpan.FromMinutes(1) }));
    // Đăng nhập và các form gửi email (đăng ký, quên mật khẩu, gửi lại email xác nhận): đếm theo IP và từng form.
    // Khóa 5 lần sai của Identity chỉ bảo vệ từng tài khoản, không chặn được một máy thử lần lượt nhiều tài khoản.
    static RateLimitPartition<string> ByIp(HttpContext http, int permits, TimeSpan window) => RateLimitPartition.GetFixedWindowLimiter(
        $"{http.Connection.RemoteIpAddress}|{http.Request.Path.Value?.ToLowerInvariant()}",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window });
    options.AddPolicy(AccountController.LoginRateLimit, http => ByIp(http, 10, TimeSpan.FromMinutes(1)));
    options.AddPolicy(AccountController.EmailFormRateLimit, http => ByIp(http, 5, TimeSpan.FromMinutes(10)));
    options.OnRejected = async (context, token) =>
    {
        // Khung chat nhận JSON; các form còn lại để trống nội dung cho UseStatusCodePages hiện trang 429
        var policy = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        if (policy == AiChatController.RateLimitPolicy)
            await context.HttpContext.Response.WriteAsJsonAsync(
                new { reply = "⏳ Bạn hỏi hơi nhanh, vui lòng chờ khoảng một phút rồi hỏi tiếp nhé." }, token);
    };
});

var app = builder.Build();

// Ghi ra cửa sổ console trợ lý chat đang dùng Gemini hay chỉ chạy offline (không in API key)
var gemini = app.Configuration.GetSection(DACN.Services.Assistant.GeminiOptions.SectionName).Get<DACN.Services.Assistant.GeminiOptions>() ?? new();
if (gemini.IsConfigured)
    app.Logger.LogInformation("Trợ lý chat: dùng Gemini (model {Model}); Gemini lỗi hoặc hết lượt miễn phí thì tự trả lời bằng trợ lý offline", gemini.Model);
else
    app.Logger.LogInformation("Trợ lý chat: chưa có Gemini API key, đang dùng trợ lý offline");

// Ghi ra cửa sổ console đã cấu hình cổng VNPay chưa (không in khóa bí mật)
var vnPay = app.Configuration.GetSection(DACN.Services.VnPay.VnPayOptions.SectionName).Get<DACN.Services.VnPay.VnPayOptions>() ?? new();
if (vnPay.IsConfigured)
    app.Logger.LogInformation("Nạp ví qua VNPay: đã cấu hình, cổng thanh toán {Url}", vnPay.PaymentUrl);
else
    app.Logger.LogInformation("Nạp ví qua VNPay: chưa có VnPay:TmnCode / VnPay:HashSecret, chỉ dùng nạp tiền giả lập");

// Tự chuyển khoản khi rút tiền: cổng mô phỏng đánh dấu "đã chuyển" mà không có tiền thật nên phải thấy rõ khi chạy thật
var payout = app.Configuration.GetSection(DACN.Services.Payout.PayoutOptions.SectionName).Get<DACN.Services.Payout.PayoutOptions>() ?? new();
if (!payout.Enabled)
    app.Logger.LogInformation("Rút tiền: Chủ sân tự chuyển khoản rồi xác nhận (Payout:Enabled đang tắt)");
else if (app.Services.GetRequiredService<DACN.Services.Payout.IPayoutGateway>().IsSimulated && !app.Environment.IsDevelopment())
    app.Logger.LogWarning("Rút tiền: đang dùng cổng chi MÔ PHỎNG ở môi trường chạy thật, khách sẽ KHÔNG nhận được tiền. Hãy tắt Payout:Enabled hoặc nối cổng chi thật");
else
    app.Logger.LogInformation("Rút tiền: tự chuyển khoản qua cổng chi, không cần duyệt");

// 5. Cấu hình HTTP Request Pipeline
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// Trang lỗi thân thiện cho 404 / 403 / 500... (thay vì trang trắng)
app.UseStatusCodePagesWithReExecute("/Home/HttpStatus", "?code={0}");

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<DACN.Services.LastSeenMiddleware>(); // ghi lần truy cập gần nhất: trang Người dùng biết ai đang hoạt động
app.UseRateLimiter(); // sau xác thực để đếm riêng từng tài khoản

// 6. Định tuyến Areas: /Admin (quản trị hệ thống) và /Owner (vận hành cụm sân), cả hai do Chủ sân / Quản lý sân dùng
app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Facility}/{action=Index}/{id?}");

// 7. Định tuyến mặc định (Customer / Public)
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// Tự động kiểm tra hoặc Seed dữ liệu mẫu khi khởi động
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    try
    {
        var context = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        
        // Tự động tạo / cập nhật database qua EF Core Migrations
        await context.Database.MigrateAsync();

        var seedLogger = services.GetRequiredService<ILogger<Program>>();

        if (app.Environment.IsDevelopment())
        {
            // Dữ liệu mẫu (tài khoản demo mật khẩu Password@123, sân, đơn, kèo): CHỈ ở Development (demo / chấm đồ án)
            await DbInitializer.SeedAsync(context, userManager);

            // Lịch sử đặt sân & đánh giá mẫu cho trang Thống kê
            await DemoHistorySeeder.SeedAsync(context, userManager);

            // Cụm sân mẫu ở nhiều tỉnh / môn (bỏ qua sân đã có, chạy lại an toàn)
            var addedFacilities = await SampleFacilitySeeder.SeedAsync(context, userManager);
            if (addedFacilities > 0) seedLogger.LogInformation("Đã thêm {Count} cụm sân mẫu.", addedFacilities);
        }
        else
        {
            // Chạy thật: chỉ tạo danh mục + tài khoản Chủ sân từ cấu hình, không có tài khoản mật khẩu mặc định
            await ProductionSeeder.SeedAsync(context, userManager, app.Configuration, seedLogger);
        }

        // Ngân hàng ảo: tạo tài khoản SYSTEM + tạo bù ví cho người dùng cũ chưa có
        var bank = services.GetRequiredService<IBankService>();
        var newWallets = await bank.BackfillAccountsAsync();
        if (newWallets > 0) seedLogger.LogInformation("Đã tạo {Count} ví ngân hàng ảo cho người dùng cũ.", newWallets);
        if (app.Environment.IsDevelopment())
        {
            var funded = await DemoWalletSeeder.SeedAsync(context, bank);
            if (funded > 0) seedLogger.LogInformation("Đã nạp tiền mẫu cho {Count} ví.", funded);
        }
    }
    catch (Exception ex)
    {
        var logger = services.GetRequiredService<ILogger<Program>>();
        // Chạy thật mà CSDL chưa sẵn sàng hoặc migration lỗi: dừng hẳn để người vận hành thấy ngay, không phục vụ trang lỗi cho khách
        if (!app.Environment.IsDevelopment())
        {
            logger.LogCritical(ex, "Không kết nối hoặc cập nhật được cơ sở dữ liệu, ứng dụng dừng khởi động.");
            throw;
        }
        logger.LogError(ex, "Chưa kết nối hoặc cập nhật được cơ sở dữ liệu. Các trang cần dữ liệu sẽ báo lỗi cho tới khi sửa xong.");
    }
}

app.Run();
