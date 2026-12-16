using DACN.Services;

namespace DACN.Tests;

/// <summary>Trạng thái "đang hoạt động" trên trang Người dùng: dựa vào lần truy cập gần nhất và lần đăng xuất.</summary>
public class UserPresenceTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ChuaDangNhapLanNao_KhongHoatDong()
    {
        Assert.False(UserPresence.IsOnline(null, null, Now));
        Assert.Equal("Chưa đăng nhập", UserPresence.LastSeenText(null, Now));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(4.9, true)]
    [InlineData(5, false)]    // đúng 5 phút: đã ngoại tuyến
    [InlineData(60, false)]
    public void HoatDong_KhiTruyCapTrong5Phut(double minutesAgo, bool expected)
    {
        Assert.Equal(expected, UserPresence.IsOnline(Now.AddMinutes(-minutesAgo), null, Now));
    }

    [Fact]
    public void DangXuat_LaNgoaiTuyenNgay()
    {
        var t = Now.AddMinutes(-1);
        Assert.False(UserPresence.IsOnline(t, t, Now));                    // vừa đăng xuất
        Assert.True(UserPresence.IsOnline(Now.AddSeconds(-10), t, Now));   // thiết bị khác vẫn đang dùng sau đó
    }

    [Theory]
    [InlineData(0.5, "Truy cập vừa xong")]
    [InlineData(12, "Truy cập 12 phút trước")]
    [InlineData(150, "Truy cập 2 giờ trước")]
    [InlineData(60 * 24 * 3, "Truy cập 3 ngày trước")]
    public void MoTaLanTruyCap(double minutesAgo, string expected)
    {
        Assert.Equal(expected, UserPresence.LastSeenText(Now.AddMinutes(-minutesAgo), Now));
    }
}
