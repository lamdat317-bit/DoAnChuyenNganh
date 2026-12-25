using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;
using DACN.Services.Payout;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DACN.Tests;

/// <summary>Cổng chi mô phỏng: nhận lệnh, chờ đủ giờ mới báo kết quả, gửi lại cùng mã không tạo lệnh mới.</summary>
public class SimulatedPayoutGatewayTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 25, 3, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private const string Ref = "RT0123456789abcdef";

    [Theory]
    [InlineData("0123456789", PayoutState.Succeeded)]
    [InlineData("0123450000", PayoutState.Failed)]
    public async Task BaoKetQuaSauKhiDuThoiGian(string accountNo, PayoutState expected)
    {
        var clock = new Clock();
        var gateway = new SimulatedPayoutGateway(Options.Create(new PayoutOptions { SimulatedDelaySeconds = 10 }), clock);
        var order = new PayoutOrder(Ref, 100_000, "970436", accountNo, "NGUYEN VAN A");

        Assert.Equal(PayoutState.NotFound, (await gateway.QueryAsync(Ref)).State);
        Assert.Equal(PayoutState.Processing, (await gateway.SubmitAsync(order)).State);
        clock.Now = clock.Now.AddSeconds(9);
        Assert.Equal(PayoutState.Processing, (await gateway.SubmitAsync(order)).State); // gửi lại không tính giờ lại từ đầu
        clock.Now = clock.Now.AddSeconds(1);

        var result = await gateway.QueryAsync(Ref);
        Assert.Equal(expected, result.State);
        Assert.False(string.IsNullOrEmpty(result.Detail));
    }

    [Fact]
    public void MaNganHang_Du6So_VaTenVuaCotBankName() => Assert.All(VietnamBanks.NameByBin, b =>
    {
        Assert.Matches("^[0-9]{6}$", b.Key);
        Assert.InRange(b.Value.Length, 1, 100);
    });
}

/// <summary>Rút tiền tự động trên SQL Server thật, cổng chi giả: tiền không bao giờ được chuyển hai lần hay vừa chuyển vừa trả về ví.</summary>
[Collection(SqlServerCollection.Name)]
public class PayoutTests
{
    private const long Start = PaymentPolicy.MaxDeposit;
    private const long Small = 200_000;
    private readonly SqlServerFixture _fx;
    private readonly FakeGateway _gateway = new();
    private bool _enabled = true;
    public PayoutTests(SqlServerFixture fx) => _fx = fx;

    /// <summary>Cổng chi giả: trạng thái do test đặt, đếm số lệnh thật sự được tạo.</summary>
    private sealed class FakeGateway : IPayoutGateway
    {
        private readonly HashSet<string> _received = new();
        public PayoutState State = PayoutState.Processing;
        public bool LoseSubmitReply;
        public int Orders { get { lock (_received) return _received.Count; } }
        public bool IsSimulated => true;

        public Task<PayoutResult> SubmitAsync(PayoutOrder order, CancellationToken cancellationToken = default)
        {
            lock (_received) _received.Add(order.Reference);
            return Task.FromResult(new PayoutResult(LoseSubmitReply ? PayoutState.Unknown : State, "chi tiết"));
        }

        public Task<PayoutResult> QueryAsync(string reference, CancellationToken cancellationToken = default)
        {
            lock (_received)
                return Task.FromResult(new PayoutResult(_received.Contains(reference) ? State : PayoutState.NotFound, "chi tiết"));
        }
    }

    [LocalDbFact]
    public async Task KhoanNho_TuChuyen_TienToiThiTuXacNhan_KhongHuyDuocGiuaChung()
    {
        var me = await AddUserAsync();
        var w = await RequestAsync(me, Small);
        Assert.Equal(WithdrawalStatus.Processing, w.Status);

        await ProcessAsync(w);
        await AssertStateAsync(w, WithdrawalStatus.Processing, Start - Small);
        Assert.False((await Do(s => s.CancelAsync(w.Id, me))).Success);
        Assert.False((await Do(s => s.RejectAsync(w.Id, "chu", "đổi ý"))).Success);
        Assert.False((await Do(s => s.MarkPaidAsync(w.Id, "chu", null))).Success);
        Assert.False((await Do(s => s.RequestAsync(me, Small, "970436", "0123456789", "A"))).Success); // yêu cầu trước chưa xong

        _gateway.State = PayoutState.Succeeded;
        await ProcessAsync(w);
        await AssertStateAsync(w, WithdrawalStatus.Paid, Start - Small);
    }

    [LocalDbFact]
    public async Task ChuyenThatBai_TraTienVeViDungMotLan_DuXuLyCungLuc()
    {
        var w = await RequestAsync(await AddUserAsync(), Small);
        _gateway.State = PayoutState.Failed;

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => ProcessAsync(w))));

        Assert.Equal(1, _gateway.Orders);
        await AssertStateAsync(w, WithdrawalStatus.Failed, Start);
        await using var db = _fx.NewContext();
        var account = await db.BankAccounts.SingleAsync(a => a.OwnerId == w.UserId);
        Assert.Equal(1, await db.BankTransactions.CountAsync(t => t.ToAccountId == account.Id && t.Type == BankTransactionType.WithdrawalReturn));
    }

    [LocalDbFact]
    public async Task ChuaRoKetQua_GiuTien_KhongTraVi_KhongGuiLenhMoi()
    {
        var w = await RequestAsync(await AddUserAsync(), Small);

        // Cổng nhận lệnh nhưng câu trả lời bị mất, sau đó cổng không trả lời được
        _gateway.LoseSubmitReply = true;
        await ProcessAsync(w);
        _gateway.State = PayoutState.Unknown;
        await ProcessAsync(w);
        await AssertStateAsync(w, WithdrawalStatus.Processing, Start - Small);

        _gateway.State = PayoutState.Succeeded;
        await ProcessAsync(w);
        Assert.Equal(1, _gateway.Orders);
        await AssertStateAsync(w, WithdrawalStatus.Paid, Start - Small);
    }

    [LocalDbFact]
    public async Task RutMucToiDa_VanTuChuyen_KhongCanDuyet()
    {
        var w = await RequestAsync(await AddUserAsync(), PaymentPolicy.MaxWithdrawal);
        Assert.Equal(WithdrawalStatus.Processing, w.Status);

        _gateway.State = PayoutState.Succeeded;
        await ProcessAsync(w);
        await AssertStateAsync(w, WithdrawalStatus.Paid, Start - PaymentPolicy.MaxWithdrawal);
        await using var db = _fx.NewContext();
        Assert.Null((await db.WalletWithdrawals.SingleAsync(x => x.Id == w.Id)).ProcessedById);
    }

    [LocalDbFact]
    public async Task TatCongChi_ChuSanTuChuyenKhoan_LenhDoDangXuLyTayDuoc()
    {
        var pending = await RequestAsync(await AddUserAsync(), Small);
        await ProcessAsync(pending);
        _enabled = false;

        Assert.False((await Do(s => s.CancelAsync(pending.Id, pending.UserId))).Success); // tiền có thể đã đi: khách vẫn không hủy được
        Assert.True((await Do(s => s.MarkPaidAsync(pending.Id, "chu", "FT1"))).Success);

        var manual = await RequestAsync(await AddUserAsync(), Small);
        Assert.Equal(WithdrawalStatus.Pending, manual.Status);
        Assert.True((await Do(s => s.CancelAsync(manual.Id, manual.UserId))).Success);
        await AssertStateAsync(manual, WithdrawalStatus.Cancelled, Start);
    }

    // ===================== Hỗ trợ =====================

    private async Task<T> Do<T>(Func<WithdrawalService, Task<T>> action)
    {
        await using var db = _fx.NewContext();
        return await action(Service(db));
    }

    private async Task ProcessAsync(WalletWithdrawal w)
    {
        await using var db = _fx.NewContext();
        await Service(db).ProcessPayoutAsync(w.Id);
    }

    private async Task<WalletWithdrawal> RequestAsync(string userId, long amount)
    {
        var result = await Do(s => s.RequestAsync(userId, amount, "970436", "0123456789", "NGUYEN VAN A"));
        Assert.True(result.Success, result.Message);
        return result.Withdrawal!;
    }

    private WithdrawalService Service(ApplicationDbContext db) => new(db, Bank(db), new SqlServerIntegrationTests.NoopNotifications(), _gateway,
        Options.Create(new PayoutOptions { Enabled = _enabled }), NullLogger<WithdrawalService>.Instance);

    private static BankService Bank(ApplicationDbContext db) => new(db, NullLogger<BankService>.Instance);

    private async Task<string> AddUserAsync()
    {
        await using var db = _fx.NewContext();
        var id = Guid.NewGuid().ToString();
        var name = $"rut-{id[..8]}@test.local";
        db.Users.Add(new ApplicationUser
        {
            Id = id, UserName = name, NormalizedUserName = name.ToUpperInvariant(), Email = name, NormalizedEmail = name.ToUpperInvariant(),
            FullName = "Khách rút tiền", Role = UserRole.Customer, SecurityStamp = id, EmailConfirmed = true
        });
        await db.SaveChangesAsync();
        await Bank(db).EnsureAccountAsync(id);
        await Bank(db).DepositAsync(id, Start);
        return id;
    }

    private async Task AssertStateAsync(WalletWithdrawal w, WithdrawalStatus status, long balance)
    {
        await using var db = _fx.NewContext();
        Assert.Equal(status, (await db.WalletWithdrawals.SingleAsync(x => x.Id == w.Id)).Status);
        Assert.Equal(balance, (await db.BankAccounts.SingleAsync(a => a.OwnerId == w.UserId)).Balance);
    }
}
