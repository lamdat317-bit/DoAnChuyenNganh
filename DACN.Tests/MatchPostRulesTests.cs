using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Quy tắc kèo ghép đội: khi nào đội trưởng được Đóng / Mở lại kèo.</summary>
public class MatchPostRulesTests
{
    private static readonly DateTime Now = new(2026, 1, 10, 12, 0, 0);

    private static MatchPost Post(MatchPostStatus status, int daysFromNow = 1, BookingStatus? bookingStatus = null) => new()
    {
        Status = status,
        MatchDate = DateOnly.FromDateTime(Now).AddDays(daysFromNow),
        StartTime = TimeSpan.FromHours(18),
        EndTime = TimeSpan.FromHours(20),
        Booking = bookingStatus.HasValue ? new Booking { Status = bookingStatus.Value } : null
    };

    [Fact]
    public void KeoDaHuy_KhongDuocMoLai()
    {
        var post = Post(MatchPostStatus.Cancelled);
        Assert.True(post.IsCancelled());
        Assert.NotNull(post.ToggleStatusBlockReason(Now));
    }

    [Fact]
    public void DonDatSanDaHuy_KhongDuocMoLaiKeo()
    {
        // Trạng thái kèo chưa kịp cập nhật nhưng đơn sân gắn với kèo đã hủy
        var post = Post(MatchPostStatus.Full, bookingStatus: BookingStatus.Cancelled);
        Assert.True(post.IsCancelled());
        Assert.NotNull(post.ToggleStatusBlockReason(Now));
    }

    [Fact]
    public void KeoDaToiGio_KhongDuocMoLai()
    {
        var post = Post(MatchPostStatus.Full, daysFromNow: -1);
        Assert.NotNull(post.ToggleStatusBlockReason(Now));
    }

    [Fact]
    public void KeoDaToiGio_KhongNhanThemNguoi_KhongDoiDanhSach()
    {
        var post = Post(MatchPostStatus.Open, daysFromNow: 0); // 18:00 hôm nay
        Assert.Null(post.AcceptBlockReason(Now));
        Assert.Null(post.LineupLockReason(Now));

        var batDau = Now.Date.AddHours(18);
        Assert.NotNull(post.AcceptBlockReason(batDau));
        Assert.NotNull(post.LineupLockReason(batDau));
    }

    [Fact]
    public void KeoDaHuy_KhongNhanThemNguoi()
    {
        Assert.NotNull(Post(MatchPostStatus.Cancelled).AcceptBlockReason(Now));
    }

    [Fact]
    public void KeoKetThuc_TheoGioHoacTrangThai()
    {
        Assert.False(Post(MatchPostStatus.Open, daysFromNow: 0).IsFinished(Now));
        Assert.True(Post(MatchPostStatus.Open, daysFromNow: -1).IsFinished(Now));   // job nền chưa kịp chạy
        Assert.True(Post(MatchPostStatus.Completed, daysFromNow: -1).IsFinished(Now));
        Assert.False(Post(MatchPostStatus.Cancelled, daysFromNow: -1).IsFinished(Now)); // đã hủy thì hiện là hủy
    }

    [Fact]
    public void KeoDaToiGio_VanDuocDongLai()
    {
        var post = Post(MatchPostStatus.Open, daysFromNow: -1);
        Assert.Null(post.ToggleStatusBlockReason(Now));
    }

    [Theory]
    [InlineData(MatchPostStatus.Open)]
    [InlineData(MatchPostStatus.Full)]
    public void KeoSapToi_DuocDongMoBinhThuong(MatchPostStatus status)
    {
        var post = Post(status, bookingStatus: BookingStatus.Confirmed);
        Assert.False(post.IsCancelled());
        Assert.Null(post.ToggleStatusBlockReason(Now));
    }

    // ===== Đăng kèo mới: không cho chọn thời điểm đã qua =====

    [Fact]
    public void DangKeo_NgayQuaKhu_BaoLoiONgay()
    {
        var error = MatchTeams.NewPostStartError(DateOnly.FromDateTime(Now).AddDays(-1), TimeSpan.FromHours(19), Now);
        Assert.Equal("MatchDate", error?.Field);
    }

    [Theory]
    [InlineData(6.0)]    // sáng nay, đã qua
    [InlineData(12.0)]   // đúng bây giờ (12:00) cũng coi là đã bắt đầu
    public void DangKeo_HomNayGioDaQua_BaoLoiOGioBatDau(double startHour)
    {
        var error = MatchTeams.NewPostStartError(DateOnly.FromDateTime(Now), TimeSpan.FromHours(startHour), Now);
        Assert.Equal("StartTime", error?.Field);
    }

    [Theory]
    [InlineData(0, 12.5)]  // hôm nay, 30 phút nữa
    [InlineData(1, 6.0)]   // ngày mai, giờ sớm vẫn hợp lệ
    public void DangKeo_ThoiDiemSapToi_HopLe(int daysFromNow, double startHour)
    {
        Assert.Null(MatchTeams.NewPostStartError(DateOnly.FromDateTime(Now).AddDays(daysFromNow), TimeSpan.FromHours(startHour), Now));
    }

    [Fact]
    public void KeoTimDoi_SoNguoiDoiKhach()
    {
        var post = new MatchPost { PostType = MatchPostType.FindOpponent, CurrentSlots = 7, TotalSlots = 14 };
        Assert.True(post.IsOpponentSearch());
        Assert.Equal(7, post.OpponentSize());
    }
}
