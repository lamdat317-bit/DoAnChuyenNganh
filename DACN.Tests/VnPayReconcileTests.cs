using System.Net;
using System.Text;
using System.Text.Json;
using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;
using DACN.Services.VnPay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DACN.Tests;

/// <summary>Đọc câu trả lời của API truy vấn giao dịch VNPay (querydr): chỉ tin khi đúng chữ ký, đúng mã giao dịch.</summary>
public class VnPayQueryTests
{
    internal const string Secret = "TESTSECRETKEY123";
    internal const string Tmn = "TESTTMN1";
    private const string Ref = "261218105126065470";

    /// <summary>Câu trả lời đã ký như VNPay gửi về.</summary>
    internal static Dictionary<string, string?> Signed(string txnRef, long amount, string transactionStatus, string secret = Secret)
    {
        var r = new Dictionary<string, string?>
        {
            ["vnp_ResponseId"] = "abc", ["vnp_Command"] = "querydr", ["vnp_ResponseCode"] = "00", ["vnp_Message"] = "Success",
            ["vnp_TmnCode"] = Tmn, ["vnp_TxnRef"] = txnRef, ["vnp_Amount"] = (amount * 100).ToString(), ["vnp_BankCode"] = "NCB",
            ["vnp_PayDate"] = "20261218105300", ["vnp_TransactionNo"] = "15773999", ["vnp_TransactionType"] = "01",
            ["vnp_TransactionStatus"] = transactionStatus, ["vnp_OrderInfo"] = "Nap tien"
        };
        r["vnp_SecureHash"] = VnPayQuery.SignResponse(r, secret);
        return r;
    }

    [Fact]
    public void BuildRequest_SignsFieldsInDocumentedOrder()
    {
        var r = VnPayQuery.BuildRequest(Tmn, Secret, Ref, "20261218105126", "20261218111500");

        var expected = $"{r["vnp_RequestId"]}|2.1.0|querydr|{Tmn}|{Ref}|20261218105126|20261218111500|127.0.0.1|{r["vnp_OrderInfo"]}";
        Assert.Equal(VnPaySigner.HmacSha512(Secret, expected), r["vnp_SecureHash"]);
        Assert.Equal(32, r["vnp_RequestId"]!.Length);
    }

    [Theory]
    [InlineData("00", VnPayQueryOutcome.Paid)]
    [InlineData("01", VnPayQueryOutcome.NotPaid)]
    [InlineData("02", VnPayQueryOutcome.Failed)]
    [InlineData("04", VnPayQueryOutcome.Failed)]
    [InlineData("05", VnPayQueryOutcome.Unknown)]
    public void Evaluate_UsesTransactionStatus(string status, VnPayQueryOutcome expected)
        => Assert.Equal(expected, VnPayQuery.Evaluate(Signed(Ref, 200_000, status), Tmn, Secret, Ref));

    [Fact]
    public void Evaluate_DoesNotTrust_WrongSignature_OtherTransaction_OrTamperedStatus()
    {
        Assert.Equal(VnPayQueryOutcome.Unknown, VnPayQuery.Evaluate(Signed(Ref, 200_000, "00", "WRONG"), Tmn, Secret, Ref));
        Assert.Equal(VnPayQueryOutcome.Unknown, VnPayQuery.Evaluate(Signed("999", 200_000, "00"), Tmn, Secret, Ref));

        var tampered = Signed(Ref, 200_000, "01");
        tampered["vnp_TransactionStatus"] = "00";
        Assert.Equal(VnPayQueryOutcome.Unknown, VnPayQuery.Evaluate(tampered, Tmn, Secret, Ref));
    }

    [Theory]
    [InlineData("""{"vnp_ResponseCode":"91","vnp_Message":"Not found"}""", VnPayQueryOutcome.NotPaid)]
    [InlineData("""{"vnp_ResponseCode":"97"}""", VnPayQueryOutcome.Unknown)]
    [InlineData("<html>Bad gateway</html>", VnPayQueryOutcome.Unknown)]
    [InlineData("[]", VnPayQueryOutcome.Unknown)]
    [InlineData("", VnPayQueryOutcome.Unknown)]
    public void Evaluate_ErrorResponses(string body, VnPayQueryOutcome expected)
        => Assert.Equal(expected, VnPayQuery.Evaluate(VnPayQuery.ParseResponse(body), Tmn, Secret, Ref));

    [Fact]
    public void CreateDateOf_IsThePrefixOfTxnRef()
        => Assert.Equal("20261218105126", VnPayService.CreateDateOf(Ref));
}

/// <summary>Lần nạp bị bỏ dở trên SQL Server thật, VNPay giả: không treo "đang chờ" mãi và không bao giờ cộng tiền 2 lần.</summary>
[Collection(SqlServerCollection.Name)]
public class VnPayReconcileTests
{
    private const long Amount = 200_000;
    private readonly SqlServerFixture _fx;
    public VnPayReconcileTests(SqlServerFixture fx) => _fx = fx;

    [LocalDbFact]
    public async Task KhachDongTabSauKhiTraTien_HoiLaiVnPay_CongTienDungMotLan()
    {
        var t = await AddTopUpAsync(minutesAgo: 3);

        // Job nền, nút "Kiểm tra kết quả" và IPN tới cùng lúc
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => ReconcileAsync(t, "00"))));

        Assert.Single(results, r => r.Status == VnPayCallbackStatus.Succeeded);
        await AssertStateAsync(t, VnPayTopUpStatus.Succeeded, Amount);
    }

    [LocalDbFact]
    public async Task ChuaTraTien_ConHanThiCho_QuaHanThiHetHan()
    {
        var fresh = await AddTopUpAsync(minutesAgo: 3);
        Assert.Equal(VnPayCallbackStatus.StillPending, (await ReconcileAsync(fresh, "01")).Status);
        await AssertStateAsync(fresh, VnPayTopUpStatus.Pending, 0);

        var old = await AddTopUpAsync(minutesAgo: 25);
        Assert.Equal(VnPayCallbackStatus.Expired, (await ReconcileAsync(old, "01")).Status);
        await AssertStateAsync(old, VnPayTopUpStatus.Expired, 0);
        Assert.DoesNotContain(old.Id, await IdsToCheckAsync()); // VNPay đã xác nhận: không hỏi nữa
    }

    [LocalDbFact]
    public async Task VnPayLoi_ConHanThiGiuNguyen_QuaHanThiHetHanNhungVanHoiLai()
    {
        var fresh = await AddTopUpAsync(minutesAgo: 3);
        Assert.Equal(VnPayCallbackStatus.Unverified, (await ReconcileAsync(fresh, null)).Status);
        await AssertStateAsync(fresh, VnPayTopUpStatus.Pending, 0);

        // Khách đã trả tiền nhưng lúc quá hạn VNPay đang lỗi: hết "đang chờ", vẫn nằm trong danh sách hỏi lại, VNPay chạy lại thì cộng tiền
        var old = await AddTopUpAsync(minutesAgo: 2 * 24 * 60);
        Assert.Equal(VnPayCallbackStatus.Unverified, (await ReconcileAsync(old, null)).Status);
        await AssertStateAsync(old, VnPayTopUpStatus.Expired, 0);
        Assert.Contains(old.Id, await IdsToCheckAsync());

        Assert.Equal(VnPayCallbackStatus.Succeeded, (await ReconcileAsync(old, "00")).Status);
        await AssertStateAsync(old, VnPayTopUpStatus.Succeeded, Amount);
        Assert.DoesNotContain(old.Id, await IdsToCheckAsync());
    }

    [LocalDbFact]
    public async Task DaHetHan_VnPayBaoTreLaDaTraTien_VanCongTien()
    {
        var t = await AddTopUpAsync(minutesAgo: 25);
        await ReconcileAsync(t, "01");

        await using (var db = _fx.NewContext())
        {
            // IPN tới trễ, sau đó VNPay gọi lại lần nữa
            var ipn = SignedCallback(t.TxnRef);
            Assert.Equal(VnPayCallbackStatus.Succeeded, (await Service(db, null).ProcessCallbackAsync(ipn)).Status);
            Assert.Equal(VnPayCallbackStatus.AlreadyProcessed, (await Service(db, null).ProcessCallbackAsync(ipn)).Status);
        }

        await AssertStateAsync(t, VnPayTopUpStatus.Succeeded, Amount);
    }

    [LocalDbFact]
    public async Task SaiSoTien_HoacCuaNguoiKhac_KhongCongTien()
    {
        var t = await AddTopUpAsync(minutesAgo: 3);

        Assert.Equal(VnPayCallbackStatus.InvalidAmount, (await ReconcileAsync(t, "00", amount: 10_000)).Status);
        await using var db = _fx.NewContext();
        Assert.Equal(VnPayCallbackStatus.NotFound, (await Service(db, null).ReconcileAsync(t.Id, "nguoi-khac")).Status);

        await AssertStateAsync(t, VnPayTopUpStatus.Pending, 0);
    }

    [LocalDbFact]
    public async Task ThanhToanTiep_ChiKhiConHan_VaGiuNguyenMaThamChieu()
    {
        var fresh = await AddTopUpAsync(minutesAgo: 3);
        var old = await AddTopUpAsync(minutesAgo: 16);
        await using var db = _fx.NewContext();
        var svc = Service(db, null);

        var url = await svc.GetResumeUrlAsync(fresh.UserId, fresh.Id, "127.0.0.1", "https://localhost/Wallet/VnPayReturn");

        Assert.Contains($"vnp_TxnRef={fresh.TxnRef}&", url);
        Assert.Contains($"vnp_CreateDate={VnPayService.CreateDateOf(fresh.TxnRef)}&", url);
        Assert.Null(await svc.GetResumeUrlAsync(old.UserId, old.Id, "127.0.0.1", "https://localhost/x"));
        Assert.Null(await svc.GetResumeUrlAsync("nguoi-khac", fresh.Id, "127.0.0.1", "https://localhost/x"));
    }

    // ===================== Hỗ trợ =====================

    private async Task<VnPayTopUp> AddTopUpAsync(int minutesAgo)
    {
        await using var db = _fx.NewContext();
        var id = Guid.NewGuid().ToString();
        var name = $"nap-{id[..8]}@test.local";
        db.Users.Add(new ApplicationUser
        {
            Id = id, UserName = name, NormalizedUserName = name.ToUpperInvariant(), Email = name, NormalizedEmail = name.ToUpperInvariant(),
            FullName = "Khách nạp ví", Role = UserRole.Customer, SecurityStamp = id, EmailConfirmed = true
        });
        var created = DateTime.UtcNow.AddMinutes(-minutesAgo);
        var topUp = new VnPayTopUp
        {
            UserId = id, Amount = Amount, CreatedAt = created, ExpiresAt = created.AddMinutes(15),
            TxnRef = VnTime.FromUtc(created).ToString("yyMMddHHmmss") + Random.Shared.Next(1_000_000).ToString("D6")
        };
        db.VnPayTopUps.Add(topUp);
        await db.SaveChangesAsync();
        await Bank(db).EnsureAccountAsync(id);
        return topUp;
    }

    private async Task<VnPayCallbackResult> ReconcileAsync(VnPayTopUp topUp, string? transactionStatus, long amount = Amount)
    {
        await using var db = _fx.NewContext();
        var body = transactionStatus == null ? null : JsonSerializer.Serialize(VnPayQueryTests.Signed(topUp.TxnRef, amount, transactionStatus));
        return await Service(db, body).ReconcileAsync(topUp.Id);
    }

    private async Task<List<long>> IdsToCheckAsync()
    {
        await using var db = _fx.NewContext();
        return await Service(db, null).GetIdsToCheckAsync();
    }

    private async Task AssertStateAsync(VnPayTopUp topUp, VnPayTopUpStatus status, long balance)
    {
        await using var db = _fx.NewContext();
        Assert.Equal(status, (await db.VnPayTopUps.SingleAsync(t => t.Id == topUp.Id)).Status);
        Assert.Equal(balance, (await db.BankAccounts.SingleAsync(a => a.OwnerId == topUp.UserId)).Balance);
    }

    private static List<KeyValuePair<string, string?>> SignedCallback(string txnRef)
    {
        var data = new Dictionary<string, string?>
        {
            ["vnp_TmnCode"] = VnPayQueryTests.Tmn, ["vnp_TxnRef"] = txnRef, ["vnp_Amount"] = (Amount * 100).ToString(),
            ["vnp_ResponseCode"] = "00", ["vnp_TransactionStatus"] = "00", ["vnp_TransactionNo"] = "15773999", ["vnp_BankCode"] = "NCB"
        };
        data["vnp_SecureHash"] = VnPaySigner.HmacSha512(VnPayQueryTests.Secret, VnPaySigner.BuildSignData(data));
        return data.ToList();
    }

    private static BankService Bank(DACN.Data.ApplicationDbContext db) => new(db, NullLogger<BankService>.Instance);

    /// <param name="body">JSON VNPay trả lời; null = VNPay đang lỗi mạng.</param>
    private static VnPayService Service(DACN.Data.ApplicationDbContext db, string? body) => new(db, Bank(db), new FakeVnPay(body),
        Options.Create(new VnPayOptions { TmnCode = VnPayQueryTests.Tmn, HashSecret = VnPayQueryTests.Secret }),
        TimeProvider.System, NullLogger<VnPayService>.Instance);

    private sealed class FakeVnPay(string? body) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            body == null
                ? throw new HttpRequestException("mất mạng")
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
