using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Loại sân, chia tiền kèo, đơn sắp tới, giá tại quầy, gỡ đánh giá, thông tin rút tiền.</summary>
public class OperationsRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 12, 0, 0);

    private static Booking At(int startHour, int endHour, BookingStatus status = BookingStatus.Confirmed) => new()
    {
        BookingDate = DateOnly.FromDateTime(Now), StartTime = TimeSpan.FromHours(startHour), EndTime = TimeSpan.FromHours(endHour), Status = status
    };

    [Fact]
    public void DonDaChoiXongSangNay_KhongConLaSapToi()
    {
        Assert.False(BookingRules.IsUpcoming(At(8, 9), Now));
        Assert.True(BookingRules.IsFinished(At(8, 9), Now));
        Assert.True(BookingRules.IsUpcoming(At(11, 13), Now)); // đang chơi
        Assert.True(BookingRules.IsUpcoming(At(18, 19), Now));
        Assert.False(BookingRules.IsUpcoming(At(18, 19, BookingStatus.Cancelled), Now));
        Assert.False(BookingRules.IsFinished(At(8, 9, BookingStatus.Cancelled), Now));
    }

    [Theory]
    [InlineData("Bóng đá", "Sân 5 người", 5)]
    [InlineData("Bóng đá", "Sân 11 người", 11)]
    [InlineData("Bóng đá", "Tiêu chuẩn", 7)]
    [InlineData("Cầu lông", "Tiêu chuẩn", 2)]
    [InlineData("Pickleball", null, 2)]
    public void SoNguoiMoiDoi_TheoMonVaLoaiSan(string sport, string? type, int expected) =>
        Assert.Equal(expected, MatchTeams.DefaultPlayersPerTeam(sport, type));

    [Theory]
    [InlineData(300_000, 14, 22_000)]
    [InlineData(200_000, 4, 50_000)]
    [InlineData(200_000, 0, 0)]
    public void ChiaTienKeo_LamTronLenHangNghin(int total, int players, int expected) =>
        Assert.Equal(expected, MatchTeams.CostPerPerson(total, players));

    [Theory]
    [InlineData("Sân 5A (Cỏ nhân tạo)", true, "Sân 5 người")]
    [InlineData("Sân 7A (Sân lớn)", true, "Sân 7 người")]
    [InlineData("Sân 5", false, "Tiêu chuẩn")]
    [InlineData("Sân VIP 1", false, "VIP")]
    public void DoanLoaiSanTuTen(string name, bool football, string expected) =>
        Assert.Equal(expected, CourtTypes.FromName(name, football));

    [Fact]
    public void SoSanhLoaiSan_BoQuaHoaThuongVaKhoangTrang()
    {
        Assert.True(CourtTypes.Same(" sân 5  người", "Sân 5 người"));
        Assert.True(CourtTypes.Same(null, CourtTypes.Default));
        Assert.False(CourtTypes.Same("Sân 5 người", "Sân 7 người"));
    }

    [Fact]
    public void GiaTaiQuay_KhacNiemYetPhaiCoLyDo()
    {
        Assert.NotNull(BookingRules.CounterPriceError("Sân 1", 200_000m, 150_000m, " "));
        Assert.Null(BookingRules.CounterPriceError("Sân 1", 200_000m, 150_000m, "Khách quen"));
        Assert.Null(BookingRules.CounterPriceError("Sân 1", 200_000m, 200_000m, null));
        Assert.Null(BookingRules.CounterPriceError("Sân 1", null, 150_000m, null)); // giờ chưa có bảng giá
    }

    [Theory]
    [InlineData(200_000, 150_000, 50_000)]
    [InlineData(200_000, 250_000, 0)]
    [InlineData(200_000, null, 0)]
    public void ChuyenSan_ChiHoanKhiSanMoiReHon(int paid, int? listed, int expected) =>
        Assert.Equal(expected, BookingRules.TransferPriceDifference(paid, listed, null));

    [Fact]
    public void HoanKhieuNai_ChiDonHoanThanhDaTra_Trong7Ngay()
    {
        var done = At(8, 9, BookingStatus.Completed);
        done.PaymentStatus = PaymentStatus.Paid;
        Assert.Null(BookingRules.GetComplaintRefundBlockReason(done, Now));
        Assert.NotNull(BookingRules.GetComplaintRefundBlockReason(done, Now.AddDays(8)));
        done.PaymentStatus = PaymentStatus.Refunded;
        Assert.NotNull(BookingRules.GetComplaintRefundBlockReason(done, Now));
        Assert.NotNull(BookingRules.GetComplaintRefundBlockReason(At(8, 9), Now));
    }

    [Fact]
    public void DeNghiGoDanhGia_KhongAnDanhGia_GoXongThiXoaDeNghi()
    {
        var review = new Review { Rating = 1 };
        Assert.NotNull(ReviewRules.DeleteReasonError("spam"));
        ReviewRules.RequestRemoval(review, "ql", "ngôn từ phản cảm", Now);
        Assert.Null(review.DeletedAt);
        Assert.Equal("ql", review.RemovalRequestedById);

        ReviewRules.MarkDeleted(review, "chu", "ngôn từ phản cảm", Now);
        Assert.NotNull(review.DeletedAt);
        Assert.Null(review.RemovalRequestedAt);
    }

    [Theory]
    [InlineData(49_999, "970436", "0123456789", "A", false)]
    [InlineData(50_000, "970436", "0123 456 789", "A", true)]
    [InlineData(50_000, "970436", "12ab", "A", false)]
    [InlineData(50_000, "", "0123456789", "A", false)]
    [InlineData(50_000, "Vietcombank", "0123456789", "A", false)]
    [InlineData(50_000, "970436", "0123456789", " ", false)]
    public void KiemTraThongTinRutTien(long amount, string bank, string no, string name, bool ok) =>
        Assert.Equal(ok, WithdrawalService.InputError(amount, bank, no, name) == null);
}
