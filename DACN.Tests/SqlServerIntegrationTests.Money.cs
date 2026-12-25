using DACN.Data;
using DACN.Models;
using DACN.Models.DTOs;
using DACN.Models.Enums;
using DACN.Repositories;
using DACN.Services;
using DACN.Services.Payout;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DACN.Tests;

/// <summary>Các luồng tiền chạy trên SQL Server thật: thanh toán, hoàn, rút, chuyển sân, bỏ giữ chỗ.</summary>
public partial class SqlServerIntegrationTests
{
    private const long Price = 200_000; // giá 1 giờ của sân tạo bằng SeedAsync

    // ===================== Thanh toán và hủy =====================

    [LocalDbFact]
    public async Task BamThanhToanNhieuLanCungLuc_ChiTruTienMotLan()
    {
        var s = await SeedAsync(courts: 1, customers: 1);
        var me = s.Customers[0];
        await DepositAsync(me, 1_000_000);
        var id = (await BookAsync(s.Courts[0], me, H(18), H(19))).Booking!.Id;

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => PayAsync(id, me))));

        Assert.Equal(1_000_000 - Price, await BalanceAsync(me));
        Assert.Equal(Price, await BalanceAsync(s.OwnerId));
        await using var db = _fx.NewContext();
        Assert.Equal(1, await db.BankTransactions.CountAsync(t => t.BookingId == id && t.Type == BankTransactionType.Payment));
    }

    [LocalDbFact]
    public async Task ViKhongDuTien_DonVanChoThanhToan()
    {
        var s = await SeedAsync(courts: 1, customers: 1);
        var me = s.Customers[0];
        await DepositAsync(me, 50_000);
        var id = (await BookAsync(s.Courts[0], me, H(18), H(19))).Booking!.Id;

        var result = await PayAsync(id, me);

        Assert.False(result.Success);
        Assert.True(result.InsufficientFunds);
        Assert.Equal(Price - 50_000, result.Shortfall);
        Assert.Equal(50_000, await BalanceAsync(me));
        await using var db = _fx.NewContext();
        Assert.Equal(PaymentStatus.Unpaid, (await db.Bookings.SingleAsync(b => b.Id == id)).PaymentStatus);
    }

    [LocalDbTheory]
    [InlineData(20, 100)]
    [InlineData(8, 50)]
    [InlineData(2, 0)]
    public async Task KhachHuy_HoanDungPhanTramTheoSoGioConLai(int hoursBefore, int percent)
    {
        var s = await SeedAsync(courts: 1, customers: 1);
        var me = s.Customers[0];
        await DepositAsync(me, Price);
        var id = (await BookAsync(s.Courts[0], me, H(18), H(19))).Booking!.Id;
        Assert.True((await PayAsync(id, me)).Success);

        await using (var db = _fx.NewContext())
        {
            var at = VnTime.ToUtc(BookingRules.At(Day, H(18)).AddHours(-hoursBefore));
            var result = await Payments(db, new MoneyClock(at)).CancelBookingAsync(id, me, "bận việc");
            Assert.True(result.Success, result.Message);
        }

        Assert.Equal(Price * percent / 100, await BalanceAsync(me));
        Assert.Equal(Price - Price * percent / 100, await BalanceAsync(s.OwnerId));
    }

    [LocalDbFact]
    public async Task HuyMotSanTrongNhom_SanConLaiGiuNguyen()
    {
        var s = await SeedAsync(courts: 2, customers: 1);
        var me = s.Customers[0];
        await DepositAsync(me, 2 * Price);
        List<Booking> group;
        await using (var db = _fx.NewContext())
        {
            var booked = await Bookings(db).CreateGroupBookingAsync(s.Courts.Select(c => Dto(c, me, H(18), H(19))).ToList());
            Assert.True(booked.IsSuccess, booked.Message);
            group = booked.Bookings;
        }
        Assert.True((await PayAsync(group[0].Id, me)).Success);
        Assert.Equal(0, await BalanceAsync(me));

        await using (var db = _fx.NewContext())
            Assert.True((await Payments(db).CancelBookingAsync(group[0].Id, me, null)).Success);

        Assert.Equal(Price, await BalanceAsync(me));
        await using var check = _fx.NewContext();
        var kept = await check.Bookings.SingleAsync(b => b.Id == group[1].Id);
        Assert.Equal((BookingStatus.Confirmed, PaymentStatus.Paid), (kept.Status, kept.PaymentStatus));
    }

    // ===================== Hoàn tiền khiếu nại =====================

    [LocalDbFact]
    public async Task HoanKhieuNai_ChiChuSan_ChiMotLan_DonVanHoanThanh()
    {
        var s = await SeedAsync(courts: 1, customers: 1);
        var me = s.Customers[0];
        await DepositAsync(me, Price);
        var id = (await BookAsync(s.Courts[0], me, H(18), H(19))).Booking!.Id;
        Assert.True((await PayAsync(id, me)).Success);
        await using (var db = _fx.NewContext())
            await db.Bookings.Where(b => b.Id == id).ExecuteUpdateAsync(x => x.SetProperty(b => b.Status, BookingStatus.Completed));

        async Task<PaymentResult> Refund(string by, long amount, string? reason)
        {
            await using var db = _fx.NewContext();
            return await Payments(db).RefundComplaintAsync(id, by, amount, reason);
        }

        Assert.False((await Refund(me, 80_000, "Hỏng đèn 30 phút")).Success);
        Assert.False((await Refund(s.OwnerId, 80_000, " ")).Success);
        Assert.False((await Refund(s.OwnerId, Price + 1, "Hỏng đèn 30 phút")).Success);
        var ok = await Refund(s.OwnerId, 80_000, "Hỏng đèn 30 phút");
        Assert.True(ok.Success, ok.Message);
        Assert.False((await Refund(s.OwnerId, 10_000, "Hỏng đèn 30 phút")).Success);

        Assert.Equal(80_000, await BalanceAsync(me));
        Assert.Equal(Price - 80_000, await BalanceAsync(s.OwnerId));
        await using var check = _fx.NewContext();
        var booking = await check.Bookings.SingleAsync(b => b.Id == id);
        Assert.Equal(BookingStatus.Completed, booking.Status);
        Assert.Equal(Price - 80_000, BookingRules.RevenueOf(booking));
    }

    // ===================== Rút tiền =====================

    [LocalDbFact]
    public async Task RutTien_GiuTienNgay_TuChoiThiTraLai_ChuyenRoiThiKhongTraLai()
    {
        var s = await SeedAsync(courts: 1, customers: 1);
        var me = s.Customers[0];
        await DepositAsync(me, 500_000);

        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => WithdrawAsync(me, 200_000))));
        var first = Assert.Single(results, r => r.Success).Withdrawal!;
        Assert.Equal(300_000, await BalanceAsync(me));

        await using (var db = _fx.NewContext())
        {
            Assert.False((await Withdrawals(db).RejectAsync(first.Id, s.OwnerId, " ")).Success);
            Assert.True((await Withdrawals(db).RejectAsync(first.Id, s.OwnerId, "Sai số tài khoản")).Success);
        }
        Assert.Equal(500_000, await BalanceAsync(me));

        var second = (await WithdrawAsync(me, 200_000)).Withdrawal!;
        await using (var db = _fx.NewContext())
            Assert.True((await Withdrawals(db).MarkPaidAsync(second.Id, s.OwnerId, "FT123")).Success);
        await using (var db = _fx.NewContext())
            Assert.False((await Withdrawals(db).CancelAsync(second.Id, me)).Success);
        Assert.Equal(300_000, await BalanceAsync(me));
        Assert.False((await WithdrawAsync(me, 400_000)).Success); // ví không đủ
    }

    // ===================== Chuyển sân =====================

    [LocalDbFact]
    public async Task ChuyenSangSanReHon_HoanChenhLechVaoVi()
    {
        var s = await SeedAsync(courts: 2, customers: 1);
        var me = s.Customers[0];
        await DepositAsync(me, Price);
        await using (var db = _fx.NewContext())
            await db.TimeSlots.Where(t => t.CourtId == s.Courts[1]).ExecuteUpdateAsync(x => x.SetProperty(t => t.Price, 150_000m));
        var id = (await BookAsync(s.Courts[0], me, H(18), H(19))).Booking!.Id;
        Assert.True((await PayAsync(id, me)).Success);

        await using (var db = _fx.NewContext())
        {
            var moved = await Ops(db).TransferBookingAsync(id, s.Courts[1], "test", s.OwnerId);
            Assert.True(moved.IsSuccess, moved.Message);
        }

        Assert.Equal(50_000, await BalanceAsync(me));
        await using var check = _fx.NewContext();
        Assert.Equal(150_000m, (await check.Bookings.SingleAsync(b => b.Id == id)).TotalAmount);
        Assert.Equal(1, await check.BankTransactions.CountAsync(t => t.BookingId == id && t.Type == BankTransactionType.PriceAdjustment));
    }

    [LocalDbFact]
    public async Task BaoTri_ChiTuChuyenSangSanCungLoai()
    {
        var s = await SeedAsync(courts: 3, customers: 2);
        await using (var db = _fx.NewContext())
        {
            await db.Courts.Where(c => c.Id == s.Courts[0] || c.Id == s.Courts[2]).ExecuteUpdateAsync(x => x.SetProperty(c => c.CourtType, "Sân 7 người"));
            await db.Courts.Where(c => c.Id == s.Courts[1]).ExecuteUpdateAsync(x => x.SetProperty(c => c.CourtType, "Sân 5 người"));
        }
        var early = (await BookAsync(s.Courts[0], s.Customers[0], H(16), H(17))).Booking!.Id;
        var late = (await BookAsync(s.Courts[0], s.Customers[0], H(18), H(19))).Booking!.Id;
        Assert.True((await BookAsync(s.Courts[2], s.Customers[1], H(18), H(19))).IsSuccess); // sân 7 còn lại đã kín 18–19

        MaintenanceResult result;
        await using (var db = _fx.NewContext())
            result = await Ops(db).AddMaintenanceAsync(s.Courts[0], BookingRules.At(Day, H(15)), BookingRules.At(Day, H(20)), "test", autoTransfer: true, s.OwnerId);

        Assert.True(result.Success, result.Message);
        Assert.Equal(late, Assert.Single(result.Unresolved).Id); // sân 5 trống nhưng khác loại nên để nhân viên quyết định
        await using var check = _fx.NewContext();
        Assert.Equal(s.Courts[2], (await check.Bookings.SingleAsync(b => b.Id == early)).CourtId);
    }

    // ===================== Chống giữ chỗ rồi bỏ =====================

    [LocalDbFact]
    public async Task ChuaXacNhanEmail_KhongDatOnlineDuoc()
    {
        var s = await SeedAsync(courts: 1, customers: 1);
        await using (var db = _fx.NewContext())
            await db.Users.Where(u => u.Id == s.Customers[0]).ExecuteUpdateAsync(x => x.SetProperty(u => u.EmailConfirmed, false));

        var result = await BookAsync(s.Courts[0], s.Customers[0], H(18), H(19));

        Assert.False(result.IsSuccess);
        Assert.Contains("email", result.Message);
    }

    [LocalDbFact]
    public async Task BoGiuChoQuaNhieuLan_TamKhongDatOnlineDuoc()
    {
        var s = await SeedAsync(courts: 1, customers: 1);
        for (int i = 0; i < PaymentPolicy.MaxAbandonedHoldsPerDay; i++)
        {
            var booked = await BookAsync(s.Courts[0], s.Customers[0], H(18), H(19));
            Assert.True(booked.IsSuccess, booked.Message);
            await using var db = _fx.NewContext();
            Assert.True((await Payments(db).CancelBookingAsync(booked.Booking!.Id, s.Customers[0], null)).Success);
        }

        var blocked = await BookAsync(s.Courts[0], s.Customers[0], H(18), H(19));

        Assert.False(blocked.IsSuccess);
        Assert.Contains("giữ chỗ", blocked.Message);
    }

    // ===================== Tại quầy và doanh thu =====================

    [LocalDbFact]
    public async Task DatTaiQuay_KhacGiaNiemYet_PhaiGhiLyDo_VaGhiTienMat()
    {
        var s = await SeedAsync(courts: 1, customers: 0);
        async Task<BookingResult> Counter(string? reason)
        {
            await using var db = _fx.NewContext();
            return await Bookings(db).CreateCounterBookingAsync(Dto(s.Courts[0], s.OwnerId, H(18), H(19)), 150_000m, true, s.OwnerId, reason);
        }

        Assert.False((await Counter(null)).IsSuccess);
        var ok = await Counter("Khách quen giảm 25%");
        Assert.True(ok.IsSuccess, ok.Message);

        await using var check = _fx.NewContext();
        var booking = await check.Bookings.SingleAsync(b => b.Id == ok.Booking!.Id);
        Assert.Equal((200_000m, "Khách quen giảm 25%"), (booking.ListedAmount, booking.PriceReason));
        Assert.Equal(150_000m, await check.BookingLogs.Where(l => l.BookingId == booking.Id).SumAsync(l => l.Amount));
    }

    [LocalDbFact]
    public async Task DoanhThuTinhBangSql_KhopVoiRevenueOf()
    {
        var s = await SeedAsync(courts: 1, customers: 1);
        await using var db = _fx.NewContext();
        int hour = 6;
        foreach (var status in Enum.GetValues<BookingStatus>())
            foreach (var payment in Enum.GetValues<PaymentStatus>())
                foreach (var refund in new decimal?[] { null, 50_000m, 200_000m })
                    db.Bookings.Add(new Booking
                    {
                        CourtId = s.Courts[0], CustomerId = s.Customers[0], CustomerName = "x", BookingDate = Day.AddDays(100 + hour++ / 10),
                        StartTime = H(6), EndTime = H(7), TotalAmount = 200_000m, Status = status, PaymentStatus = payment, RefundAmount = refund, CheckInCode = TicketCode.New()
                    });
        await db.SaveChangesAsync();

        var query = db.Bookings.Where(b => b.CourtId == s.Courts[0]);
        var expected = (await query.AsNoTracking().ToListAsync()).Sum(BookingRules.RevenueOf);
        var grouped = await query.SelectRevenue().GroupBy(r => r.FacilityId).Select(g => new { g.Key, Total = g.Sum(r => r.Revenue) }).SingleAsync();

        Assert.True(expected > 0);
        Assert.Equal(expected, grouped.Total);
    }

    // ===================== Hỗ trợ =====================

    private static BankService Bank(ApplicationDbContext db) => new(db, NullLogger<BankService>.Instance);

    private static PaymentService Payments(ApplicationDbContext db, TimeProvider? clock = null) =>
        new(db, Bank(db), new NoopNotifications(), NullLogger<PaymentService>.Instance, clock);

    private static BookingService Bookings(ApplicationDbContext db) =>
        new(new UnitOfWork(db), NullLogger<BookingService>.Instance, new NoopNotifications());

    private static CourtOperationsService Ops(ApplicationDbContext db) =>
        new(new UnitOfWork(db), Bank(db), new NoopNotifications(), NullLogger<CourtOperationsService>.Instance);

    private static readonly IOptions<PayoutOptions> NoPayout = Options.Create(new PayoutOptions());

    private static WithdrawalService Withdrawals(ApplicationDbContext db) =>
        new(db, Bank(db), new NoopNotifications(), new SimulatedPayoutGateway(NoPayout, TimeProvider.System), NoPayout, NullLogger<WithdrawalService>.Instance);

    private static BookingDto Dto(int courtId, string customerId, TimeSpan start, TimeSpan end) => new()
    {
        CourtId = courtId, CustomerId = customerId, CustomerName = "Khách test", CustomerPhone = "0900000000",
        BookingDate = Day, StartTime = start, EndTime = end
    };

    private async Task DepositAsync(string userId, long amount)
    {
        await using var db = _fx.NewContext();
        await Bank(db).EnsureAccountAsync(userId);
        await Bank(db).DepositAsync(userId, amount);
    }

    private async Task<PaymentResult> PayAsync(int bookingId, string userId)
    {
        await using var db = _fx.NewContext();
        return await Payments(db).PayWithWalletAsync(bookingId, userId);
    }

    private async Task<WithdrawalResult> WithdrawAsync(string userId, long amount)
    {
        await using var db = _fx.NewContext();
        return await Withdrawals(db).RequestAsync(userId, amount, "970436", "0123456789", "NGUYEN VAN A");
    }

    private async Task<long> BalanceAsync(string userId)
    {
        await using var db = _fx.NewContext();
        return (await db.BankAccounts.SingleAsync(a => a.OwnerId == userId)).Balance;
    }

    private sealed class MoneyClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    }
}

/// <summary>[Theory] tự bỏ qua khi máy không kết nối được SQL Server.</summary>
public sealed class LocalDbTheoryAttribute : TheoryAttribute
{
    public LocalDbTheoryAttribute()
    {
        if (SqlServerFixture.UnavailableReason is { } reason) Skip = reason;
    }
}
