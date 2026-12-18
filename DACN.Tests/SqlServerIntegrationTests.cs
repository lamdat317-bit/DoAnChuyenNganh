using DACN.Data;
using DACN.Models;
using DACN.Models.DTOs;
using DACN.Models.Enums;
using DACN.Models.ViewModels;
using DACN.Repositories;
using DACN.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DACN.Tests;

/// <summary>
/// Kiểm thử tích hợp trên SQL Server thật (LocalDB): các quy tắc chỉ đúng khi có database thật
/// (transaction Serializable, sp_getapplock, câu truy vấn EF dịch ra SQL).
/// Tự tạo database riêng SportBookingDb_Test bằng toàn bộ migration, xóa đi khi chạy xong.
/// Máy không có LocalDB thì tự bỏ qua; đổi máy chủ bằng biến môi trường DACN_TEST_SQL.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class SqlServerIntegrationTests
{
    private readonly SqlServerFixture _fx;
    public SqlServerIntegrationTests(SqlServerFixture fx) => _fx = fx;

    private static readonly DateOnly Day = VnTime.TodayDate.AddDays(2);
    private static TimeSpan H(int h) => TimeSpan.FromHours(h);

    // ===================== Đặt sân đồng thời =====================

    [LocalDbFact]
    public async Task HaiKhachCungDatMotKhungGio_ChiMotNguoiThanhCong()
    {
        var s = await SeedAsync(courts: 1, customers: 6);

        var results = await Task.WhenAll(s.Customers.Select(c => Task.Run(() => BookAsync(s.Courts[0], c, H(18), H(19)))));

        Assert.Single(results, r => r.IsSuccess);
        Assert.Equal(1, await CountActiveAsync(s.Courts[0], H(18), H(19)));
    }

    [LocalDbFact]
    public async Task HaiSanDungChungMatSan_DatCungGio_ChiMotDonThanhCong()
    {
        // Sân 7 người ghép từ 2 sân 5: đặt sân 7 và sân 5 cùng giờ thì chỉ 1 đơn được nhận
        var s = await SeedAsync(courts: 2, customers: 2, linkFirstTwo: true);

        var results = await Task.WhenAll(
            Task.Run(() => BookAsync(s.Courts[0], s.Customers[0], H(18), H(19))),
            Task.Run(() => BookAsync(s.Courts[1], s.Customers[1], H(18), H(19))));

        Assert.Single(results, r => r.IsSuccess);
    }

    [LocalDbFact]
    public async Task ChuyenSanTrongLucKhachKhacDatSanDich_ChiMotThaoTacThanhCong()
    {
        var s = await SeedAsync(courts: 2, customers: 2);
        var first = await BookAsync(s.Courts[0], s.Customers[0], H(18), H(19));
        Assert.True(first.IsSuccess, first.Message);

        var transfer = Task.Run(async () =>
        {
            await using var db = _fx.NewContext();
            var ops = new CourtOperationsService(new UnitOfWork(db), new NoopNotifications(), NullLogger<CourtOperationsService>.Instance);
            return await ops.TransferBookingAsync(first.Booking!.Id, s.Courts[1], "test", s.OwnerId);
        });
        var booking = Task.Run(() => BookAsync(s.Courts[1], s.Customers[1], H(18), H(19)));
        var results = await Task.WhenAll(transfer, booking);

        Assert.Single(results, r => r.IsSuccess);
        Assert.Equal(1, await CountActiveAsync(s.Courts[1], H(18), H(19)));
    }

    [LocalDbFact]
    public async Task KhungGioChuaCoGia_KhongDatDuoc()
    {
        var s = await SeedAsync(courts: 1, customers: 1, slots: new[] { (H(6), H(18), 200_000m) });

        var result = await BookAsync(s.Courts[0], s.Customers[0], H(18), H(19));

        Assert.False(result.IsSuccess);
        Assert.Contains("chưa có bảng giá", result.Message);
    }

    // ===================== Tìm sân còn trống (truy vấn dịch ra SQL) =====================

    [LocalDbFact]
    public async Task TimSanConTrong_BoQuaSanDaDat_BaoTri_ChuaCoGia()
    {
        var booked = await SeedAsync(courts: 1, customers: 1);
        Assert.True((await BookAsync(booked.Courts[0], booked.Customers[0], H(18), H(19))).IsSuccess);

        var maintained = await SeedAsync(courts: 1, customers: 0);
        await using (var db = _fx.NewContext())
        {
            db.CourtMaintenances.Add(new CourtMaintenance { CourtId = maintained.Courts[0], StartAt = BookingRules.At(Day, H(18)), EndAt = BookingRules.At(Day, H(20)) });
            await db.SaveChangesAsync();
        }

        // Bảng giá ghép từ 2 khung liền nhau 06–08, 08–10 (không có khung nào phủ trọn 07–09)
        var partial = await SeedAsync(courts: 1, customers: 0, slots: new[] { (H(6), H(8), 100_000m), (H(8), H(10), 150_000m) });
        var free = await SeedAsync(courts: 1, customers: 0);
        var ids = new[] { booked.FacilityId, maintained.FacilityId, partial.FacilityId, free.FacilityId };

        Assert.Equal(new[] { free.FacilityId }.Order(), (await SearchFreeAsync(ids, H(18), H(19))).Order());
        // Bảo trì 18–20 không chạm khung 20–21; đơn 18–19 cũng không
        Assert.Equal(new[] { booked.FacilityId, maintained.FacilityId, free.FacilityId }.Order(), (await SearchFreeAsync(ids, H(20), H(21))).Order());
        Assert.DoesNotContain(maintained.FacilityId, await SearchFreeAsync(ids, H(19), H(20)));
        Assert.Contains(partial.FacilityId, await SearchFreeAsync(ids, H(7), H(9)));        // 2 khung nối nhau vẫn phủ kín
        Assert.DoesNotContain(partial.FacilityId, await SearchFreeAsync(ids, H(9), H(11)));  // 10–11 chưa có giá
    }

    [LocalDbFact]
    public async Task TimSan_LocGiaVaSapXep_ChayTrongSql()
    {
        var cheap = await SeedAsync(courts: 1, customers: 0, slots: new[] { (H(6), H(23), 100_000m) });
        var pricey = await SeedAsync(courts: 1, customers: 0, slots: new[] { (H(6), H(23), 400_000m) });
        var noPrice = await SeedAsync(courts: 1, customers: 0, slots: Array.Empty<(TimeSpan, TimeSpan, decimal)>());
        var ids = new[] { cheap.FacilityId, pricey.FacilityId, noPrice.FacilityId };

        await using var db = _fx.NewContext();
        var svc = new DACN.Services.FacilityService(new UnitOfWork(db));
        var asc = await svc.SearchAsync(new FacilitySearchQuery { Ids = ids, SortBy = "price_asc", IncludeMap = false });
        var capped = await svc.SearchAsync(new FacilitySearchQuery { Ids = ids, MaxPrice = 200_000, IncludeMap = false });

        Assert.Equal(new[] { cheap.FacilityId, pricey.FacilityId, noPrice.FacilityId }, asc.Items.Select(f => f.Id)); // chưa có giá đứng cuối
        Assert.Equal(0m, asc.Items[2].MinPrice);
        Assert.Equal(new[] { cheap.FacilityId }, capped.Items.Select(f => f.Id));
    }

    // ===================== Ghép kèo (truy vấn dịch ra SQL) =====================

    [LocalDbFact]
    public async Task GoiYKeo_DungMonHayChoi_BoKeoTrungLich()
    {
        var s = await SeedAsync(courts: 1, customers: 2);
        var me = s.Customers[0];
        Assert.True((await BookAsync(s.Courts[0], me, H(18), H(19))).IsSuccess);

        int sameTime, otherTime;
        await using (var db = _fx.NewContext())
        {
            MatchPost Post(TimeSpan start) => new()
            {
                CreatorId = s.Customers[1], SportTypeId = s.SportTypeId, FacilityId = s.FacilityId, Title = "Kèo test",
                VenueName = "Sân test", Description = "test", MatchDate = Day, StartTime = start, EndTime = start + H(1),
                TotalSlots = 10, CurrentSlots = 5, ContactPhone = "0900000000"
            };
            var a = Post(H(18)); var b = Post(H(20));
            db.MatchPosts.AddRange(a, b);
            await db.SaveChangesAsync();
            sameTime = a.Id; otherTime = b.Id;
        }

        await using var ctx = _fx.NewContext();
        var (profile, suggestions) = await new MatchmakingService(new UnitOfWork(ctx)).SuggestAsync(me, take: 50);

        Assert.Equal(s.SportTypeId, profile.SportTypeId);
        Assert.Contains(suggestions, x => x.Post.Id == otherTime);
        Assert.DoesNotContain(suggestions, x => x.Post.Id == sameTime); // trùng giờ sân mình đã đặt
    }

    // ===================== Hỗ trợ =====================

    private sealed record Seeded(int FacilityId, int[] Courts, string[] Customers, string OwnerId, int SportTypeId);

    private async Task<Seeded> SeedAsync(int courts, int customers, bool linkFirstTwo = false,
        (TimeSpan Start, TimeSpan End, decimal Price)[]? slots = null)
    {
        slots ??= new[] { (H(6), H(23), 200_000m) };
        await using var db = _fx.NewContext();
        var tag = Guid.NewGuid().ToString("N")[..8];

        ApplicationUser User(string role, UserRole r)
        {
            var id = Guid.NewGuid().ToString();
            var name = $"{role}-{tag}-{id[..4]}@test.local";
            return new ApplicationUser
            {
                Id = id, UserName = name, NormalizedUserName = name.ToUpperInvariant(), Email = name, NormalizedEmail = name.ToUpperInvariant(),
                FullName = $"{role} {tag}", Role = r, SecurityStamp = Guid.NewGuid().ToString(), EmailConfirmed = true
            };
        }

        var owner = User("owner", UserRole.Owner);
        var buyers = Enumerable.Range(0, customers).Select(_ => User("khach", UserRole.Customer)).ToList();
        db.Users.Add(owner);
        db.Users.AddRange(buyers);

        var sport = await db.SportTypes.OrderBy(x => x.Id).FirstOrDefaultAsync() ?? new SportType { Name = "Bóng đá" };
        var facility = new Facility
        {
            OwnerId = owner.Id, Name = $"Cụm sân {tag}", Address = $"{tag} Đường Test", SportType = sport,
            OpeningTime = H(6), ClosingTime = H(23), ApprovalStatus = FacilityApprovalStatus.Approved
        };
        for (int i = 0; i < courts; i++)
        {
            var court = new Court { Name = $"Sân {i + 1}", IsActive = true };
            foreach (var (start, end, price) in slots) court.TimeSlots.Add(new TimeSlot { StartTime = start, EndTime = end, Price = price });
            facility.Courts.Add(court);
        }
        db.Facilities.Add(facility);
        await db.SaveChangesAsync();

        var courtIds = facility.Courts.OrderBy(c => c.Id).Select(c => c.Id).ToArray();
        if (linkFirstTwo)
        {
            db.CourtLinks.Add(CourtLink.Between(courtIds[0], courtIds[1]));
            await db.SaveChangesAsync();
        }
        return new Seeded(facility.Id, courtIds, buyers.Select(b => b.Id).ToArray(), owner.Id, facility.SportTypeId);
    }

    private async Task<BookingResult> BookAsync(int courtId, string customerId, TimeSpan start, TimeSpan end)
    {
        await using var db = _fx.NewContext();
        var svc = new BookingService(new UnitOfWork(db), NullLogger<BookingService>.Instance, new NoopNotifications());
        return await svc.CreateBookingAsync(new BookingDto
        {
            CourtId = courtId, CustomerId = customerId, CustomerName = "Khách test", CustomerPhone = "0900000000",
            BookingDate = Day, StartTime = start, EndTime = end
        });
    }

    private async Task<int> CountActiveAsync(int courtId, TimeSpan start, TimeSpan end)
    {
        await using var db = _fx.NewContext();
        return await db.Bookings.Where(BookingRules.IsActive(BookingRules.SlotReleaseThreshold(DateTime.UtcNow)))
            .CountAsync(b => b.CourtId == courtId && b.BookingDate == Day && b.StartTime < end && b.EndTime > start);
    }

    private async Task<List<int>> SearchFreeAsync(int[] ids, TimeSpan from, TimeSpan to)
    {
        await using var db = _fx.NewContext();
        var result = await new DACN.Services.FacilityService(new UnitOfWork(db)).SearchAsync(new FacilitySearchQuery
        {
            Ids = ids, FreeDate = Day, FreeFrom = from, FreeTo = to, IncludeMap = false
        });
        return result.Items.Select(f => f.Id).ToList();
    }

    private sealed class NoopNotifications : INotificationService
    {
        public Task NotifyUserAsync(string userId, string title, string? message, string? url, string icon = "bi-bell", string tone = "green", bool sendEmail = false) => Task.CompletedTask;
        public Task NotifyFacilityOwnerAsync(int facilityId, string title, string? message, string? url, string icon = "bi-bell", string tone = "green") => Task.CompletedTask;
        public Task NotifyOwnersAsync(string title, string? message, string? url, string icon = "bi-bell", string tone = "blue") => Task.CompletedTask;
        public Task<int> CountUnreadAsync(string userId) => Task.FromResult(0);
        public Task<List<Notification>> GetLatestAsync(string userId, int take) => Task.FromResult(new List<Notification>());
        public Task MarkAllReadAsync(string userId) => Task.CompletedTask;
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "SqlServer";
}

/// <summary>[Fact] tự bỏ qua khi máy không kết nối được SQL Server.</summary>
public sealed class LocalDbFactAttribute : FactAttribute
{
    public LocalDbFactAttribute()
    {
        if (SqlServerFixture.UnavailableReason is { } reason) Skip = reason;
    }
}

public sealed class SqlServerFixture : IAsyncLifetime
{
    public static string ConnectionString =>
        Environment.GetEnvironmentVariable("DACN_TEST_SQL")
        ?? @"Server=(localdb)\MSSQLLocalDB;Database=SportBookingDb_Test;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True";

    private static readonly Lazy<string?> Unavailable = new(() =>
    {
        try
        {
            var master = new SqlConnectionStringBuilder(ConnectionString) { InitialCatalog = "master", ConnectTimeout = 10 };
            using var conn = new SqlConnection(master.ConnectionString);
            conn.Open();
            return null;
        }
        catch (Exception ex)
        {
            return $"Không kết nối được SQL Server để chạy kiểm thử tích hợp ({ex.Message.Split('\n')[0].Trim()}). Đặt biến môi trường DACN_TEST_SQL nếu dùng máy chủ khác.";
        }
    });

    public static string? UnavailableReason => Unavailable.Value;

    public ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(ConnectionString).Options);

    public async Task InitializeAsync()
    {
        if (UnavailableReason != null) return;
        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync(); // chạy toàn bộ migration: kiểm tra luôn migration mới nhất
    }

    public async Task DisposeAsync()
    {
        if (UnavailableReason != null) return;
        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }
}
