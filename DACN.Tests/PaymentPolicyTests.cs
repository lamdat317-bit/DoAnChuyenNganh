using DACN.Services;

namespace DACN.Tests;

/// <summary>Chính sách hoàn tiền khi khách tự hủy, quy đổi tiền và mã vé check-in.</summary>
public class PaymentPolicyTests
{
    [Theory]
    [InlineData(48.0, 100)]
    [InlineData(12.0, 100)]   // đúng mốc 12 tiếng: vẫn hoàn 100%
    [InlineData(11.99, 50)]
    [InlineData(6.0, 50)]     // đúng mốc 6 tiếng: hoàn 50%
    [InlineData(5.99, 0)]
    [InlineData(-1.0, 0)]
    public void RefundPercent_TheoSoGioConLai(double hoursBeforeStart, int expected)
    {
        Assert.Equal(expected, PaymentPolicy.RefundPercent(hoursBeforeStart));
    }

    [Theory]
    [InlineData(300_000L, 100, 300_000L)]
    [InlineData(300_000L, 50, 150_000L)]
    [InlineData(150_001L, 50, 75_000L)]  // làm tròn xuống, không hoàn dư 1 đồng
    [InlineData(300_000L, 0, 0L)]
    public void RefundAmount_TinhTheoPhanTram(long paid, int percent, long expected)
    {
        Assert.Equal(expected, PaymentPolicy.RefundAmount(paid, percent));
    }

    [Fact]
    public void ToVnd_SoDongNguyen_DoiDuoc()
    {
        Assert.Equal(180_000L, Money.ToVnd(180_000m));
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(1.5)]
    public void ToVnd_SoAmHoacLe_BaoLoi(double amount)
    {
        Assert.Throws<BankException>(() => Money.ToVnd((decimal)amount));
    }

    [Fact]
    public void TicketCode_MaMoi_Dung8KyTuKhongDeNham()
    {
        var code = TicketCode.New();
        Assert.Equal(TicketCode.Length, code.Length);
        Assert.DoesNotContain(code, c => "01OIL".Contains(c));
    }

    [Theory]
    [InlineData("datsan247:abcd-efgh", "ABCDEFGH")] // nội dung quét từ QR
    [InlineData(" abcd efgh ", "ABCDEFGH")]          // nhân viên tự gõ
    [InlineData("ABC", null)]
    [InlineData(null, null)]
    public void TicketCode_Normalize(string? input, string? expected)
    {
        Assert.Equal(expected, TicketCode.Normalize(input));
    }

    [Fact]
    public void TicketCode_Pretty_ChenGachGiua()
    {
        Assert.Equal("ABCD-EFGH", TicketCode.Pretty("ABCDEFGH"));
    }
}
