using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Hạng thành viên (Thường / Bạc / Vàng) theo chi tiêu 12 tháng và tiền sân được giảm.</summary>
public class MembershipPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);

    private static Booking Paid(decimal amount, DateTime paidAt, BookingStatus status = BookingStatus.Completed) => new()
    {
        TotalAmount = amount,
        Status = status,
        PaymentStatus = PaymentStatus.Paid,
        PaidAt = paidAt,
        CreatedAt = paidAt
    };

    [Theory]
    [InlineData(0, VipTier.Standard)]
    [InlineData(1_999_999, VipTier.Standard)]
    [InlineData(2_000_000, VipTier.Silver)]    // đúng mốc: lên Bạc
    [InlineData(4_999_999, VipTier.Silver)]
    [InlineData(5_000_000, VipTier.Gold)]      // đúng mốc: lên Vàng
    [InlineData(50_000_000, VipTier.Gold)]
    public void TierFor_TheoChiTieu(long spent, VipTier expected)
    {
        Assert.Equal(expected, MembershipPolicy.TierFor(spent));
    }

    [Theory]
    [InlineData(VipTier.Standard, 200_000, 0)]
    [InlineData(VipTier.Silver, 200_000, 10_000)]
    [InlineData(VipTier.Gold, 200_000, 20_000)]
    [InlineData(VipTier.Silver, 125_010, 6_250)]   // 6.250,5đ làm tròn xuống
    [InlineData(VipTier.Gold, 0, 0)]
    public void DiscountFor_GiamPhanTramTienSan(VipTier tier, long courtAmount, long expected)
    {
        var discount = MembershipPolicy.DiscountFor(tier, courtAmount);
        Assert.Equal(expected, discount);
        Assert.Equal(decimal.Truncate(discount), discount); // luôn là số đồng chẵn
    }

    [Fact]
    public void StatusFrom_ChiTinhDonTrong12Thang()
    {
        var bookings = new[]
        {
            Paid(1_500_000, Now.AddDays(-10)),
            Paid(600_000, Now.AddDays(-364)),
            Paid(9_000_000, Now.AddDays(-366)), // quá 12 tháng: không tính
        };

        var s = MembershipPolicy.StatusFrom(bookings, Now);

        Assert.Equal(2_100_000, s.Spent);
        Assert.Equal(VipTier.Silver, s.Tier);
        Assert.Equal(5, s.DiscountPercent);
    }

    [Fact]
    public void StatusFrom_TruPhanDaHoan_VaBoDonTaiQuay()
    {
        var refunded = Paid(1_000_000, Now.AddDays(-5), BookingStatus.Cancelled);
        refunded.PaymentStatus = PaymentStatus.Refunded;
        refunded.RefundAmount = 1_000_000;                    // hoàn đủ: không tính

        var halfRefund = Paid(800_000, Now.AddDays(-5), BookingStatus.Cancelled);
        halfRefund.PaymentStatus = PaymentStatus.Refunded;
        halfRefund.RefundAmount = 400_000;                    // hoàn 50%: tính phần giữ lại

        var counter = Paid(3_000_000, Now.AddDays(-5));
        counter.IsCounterBooking = true;                      // đơn tại quầy: không tính

        var unpaid = Paid(2_000_000, Now.AddDays(-5));
        unpaid.PaymentStatus = PaymentStatus.Unpaid;          // chưa trả: không tính

        var s = MembershipPolicy.StatusFrom(new[] { refunded, halfRefund, counter, unpaid, Paid(300_000, Now.AddDays(-1)) }, Now);

        Assert.Equal(700_000, s.Spent);
        Assert.Equal(VipTier.Standard, s.Tier);
    }

    [Fact]
    public void StatusFrom_DonDaTraTienNhungChuaChoi_KhongTinh()
    {
        // Đơn đã trả tiền nhưng chưa tới giờ chơi: khách còn tự hủy được để lấy lại tiền nên chưa tính lên hạng
        var upcoming = Paid(6_000_000, Now.AddDays(-1), BookingStatus.Confirmed);
        var s = MembershipPolicy.StatusFrom(new[] { upcoming }, Now);
        Assert.Equal(0, s.Spent);
        Assert.Equal(VipTier.Standard, s.Tier);
    }

    [Fact]
    public void StatusFrom_TraTruocRoiHuy_KhongLenHangDuoc()
    {
        // Kịch bản lách: trả 6 triệu cho các đơn ở xa, rồi hủy trước 12 tiếng để được hoàn 100%
        var cancelled = Paid(6_000_000, Now.AddDays(-2), BookingStatus.Cancelled);
        cancelled.PaymentStatus = PaymentStatus.Refunded;
        cancelled.RefundAmount = 6_000_000;
        Assert.Equal(VipTier.Standard, MembershipPolicy.StatusFrom(new[] { cancelled }, Now).Tier);
        Assert.True(MembershipPolicy.IsFinal(cancelled));
        Assert.False(MembershipPolicy.IsFinal(Paid(1, Now, BookingStatus.Confirmed)));
    }

    [Fact]
    public void TienDo_LenHangTiepTheo()
    {
        var standard = new MemberStatus(VipTier.Standard, 500_000);
        Assert.Equal(VipTier.Silver, standard.NextTier);
        Assert.Equal(1_500_000, standard.RemainingToNext);
        Assert.Equal(25, standard.ProgressPercent);

        var silver = new MemberStatus(VipTier.Silver, 4_000_000);
        Assert.Equal(VipTier.Gold, silver.NextTier);
        Assert.Equal(1_000_000, silver.RemainingToNext);
        Assert.Equal(80, silver.ProgressPercent);

        var gold = new MemberStatus(VipTier.Gold, 7_000_000);
        Assert.Null(gold.NextTier);
        Assert.Null(gold.RemainingToNext);
        Assert.Equal(100, gold.ProgressPercent);
    }

    [Fact]
    public void NhanHang()
    {
        Assert.Equal("Thường", MembershipPolicy.Label(VipTier.Standard));
        Assert.Equal("Bạc", MembershipPolicy.Label(VipTier.Silver));
        Assert.Equal("Vàng", MembershipPolicy.Label(VipTier.Gold));
    }
}
