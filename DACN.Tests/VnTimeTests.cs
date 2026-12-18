using DACN.Services;

namespace DACN.Tests;

/// <summary>Giờ Việt Nam không phụ thuộc múi giờ máy chủ (máy chủ đặt UTC như Azure / Docker vẫn đúng).</summary>
public class VnTimeTests
{
    [Fact]
    public void FromUtc_CongBayTieng_QuaNgayMoi()
    {
        var utc = new DateTime(2026, 1, 1, 17, 30, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 1, 2, 0, 30, 0), VnTime.FromUtc(utc));
    }

    [Fact]
    public void FromUtc_GiaTriDocTuDatabase_KindUnspecified_VanCoiLaUtc()
    {
        // EF Core đọc cột datetime2 ra Kind = Unspecified
        var fromDb = new DateTime(2026, 6, 1, 1, 0, 0, DateTimeKind.Unspecified);
        Assert.Equal(new DateTime(2026, 6, 1, 8, 0, 0), VnTime.FromUtc(fromDb));
    }

    [Fact]
    public void ToUtc_LaPhepNguocCuaFromUtc()
    {
        var vn = new DateTime(2026, 3, 15, 6, 15, 0);
        Assert.Equal(new DateTime(2026, 3, 14, 23, 15, 0), VnTime.ToUtc(vn));
        Assert.Equal(vn, VnTime.FromUtc(VnTime.ToUtc(vn)));
    }

    [Fact]
    public void Now_LechUtcDungBayTieng()
    {
        var diff = VnTime.Now - DateTime.UtcNow;
        Assert.InRange(diff.TotalHours, 6.99, 7.01);
    }

    [Fact]
    public void NowFrom_DungDongHoDuocTruyenVao()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 31, 20, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTime(2027, 1, 1, 3, 0, 0), VnTime.NowFrom(clock));
    }

    [Fact]
    public void FromUtc_Nullable_GiuNguyenNull()
    {
        Assert.Null(VnTime.FromUtc((DateTime?)null));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
