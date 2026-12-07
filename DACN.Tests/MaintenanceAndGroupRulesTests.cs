using DACN.Models;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Quy tắc bảo trì sân con và đặt nhiều sân 1 lần (mã nhóm).</summary>
public class MaintenanceAndGroupRulesTests
{
    private static readonly DateOnly Day = new(2026, 12, 10);
    private static TimeSpan H(double hours) => TimeSpan.FromHours(hours);

    private static CourtMaintenance M(DateTime start, DateTime end) =>
        new() { CourtId = 1, StartAt = start, EndAt = end };

    private static DateTime At(int day, double hour) => new DateTime(2026, 12, day).AddHours(hour);

    [Fact]
    public void OverlapsMaintenance_TrungMotPhan_True()
    {
        var m = M(At(10, 8), At(10, 12));
        Assert.True(BookingRules.OverlapsMaintenance(m, Day, H(11), H(13)));
        Assert.True(BookingRules.OverlapsMaintenance(m, Day, H(7), H(9)));
    }

    [Fact]
    public void OverlapsMaintenance_SatMep_KhongTinhLaTrung()
    {
        // Bảo trì 08:00–12:00: đơn 12:00–13:00 và 07:00–08:00 vẫn đặt được
        var m = M(At(10, 8), At(10, 12));
        Assert.False(BookingRules.OverlapsMaintenance(m, Day, H(12), H(13)));
        Assert.False(BookingRules.OverlapsMaintenance(m, Day, H(7), H(8)));
    }

    [Fact]
    public void OverlapsMaintenance_BaoTriNhieuNgay_ChanNgayGiua()
    {
        var m = M(At(9, 20), At(11, 6));
        Assert.True(BookingRules.OverlapsMaintenance(m, Day, H(15), H(16)));
    }

    [Fact]
    public void OverlapsMaintenance_CaKetThuc24h_SoSanhDungNuaDem()
    {
        // Bảo trì từ 00:00 hôm sau: ca 23:00–24:00 hôm nay không bị chặn
        var m = M(At(11, 0), At(11, 6));
        Assert.False(BookingRules.OverlapsMaintenance(m, Day, H(23), BookingRules.EndOfDay));
        Assert.True(BookingRules.OverlapsMaintenance(M(At(10, 23.5), At(11, 2)), Day, H(23), BookingRules.EndOfDay));
    }

    [Fact]
    public void FindMaintenance_ChiTraVeLichTrung()
    {
        var list = new[] { M(At(10, 6), At(10, 8)), M(At(10, 18), At(10, 20)) };
        Assert.Same(list[1], BookingRules.FindMaintenance(list, Day, H(19), H(21)));
        Assert.Null(BookingRules.FindMaintenance(list, Day, H(9), H(17)));
    }

    [Fact]
    public void CountHoldGroups_DonCungNhomChiTinhMotLuot()
    {
        var holds = new (int Id, string? GroupCode)[]
        {
            (1, "GABCDEFG"), (2, "GABCDEFG"), (3, "GABCDEFG"), // đặt 3 sân 1 lần
            (4, null)                                           // 1 đơn lẻ
        };
        Assert.Equal(2, BookingRules.CountHoldGroups(holds));
    }

    [Fact]
    public void CountHoldGroups_DonLeMoiDonMotLuot()
    {
        Assert.Equal(2, BookingRules.CountHoldGroups(new (int, string?)[] { (1, null), (2, null) }));
        Assert.Equal(0, BookingRules.CountHoldGroups(Array.Empty<(int, string?)>()));
    }

    [Fact]
    public void NewGroupCode_DungDinhDangVaKhongTrungLap()
    {
        var a = BookingRules.NewGroupCode();
        var b = BookingRules.NewGroupCode();
        Assert.StartsWith("G", a);
        Assert.Equal(8, a.Length);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void MaintenanceText_CungNgayVaQuaNgay()
    {
        Assert.Equal("10/12 08:00 – 12:00", BookingRules.MaintenanceText(M(At(10, 8), At(10, 12))));
        Assert.Equal("10/12 20:00 – 24:00", BookingRules.MaintenanceText(M(At(10, 20), At(11, 0))));
        Assert.Equal("09/12 20:00 – 11/12 06:00", BookingRules.MaintenanceText(M(At(9, 20), At(11, 6))));
    }
}
