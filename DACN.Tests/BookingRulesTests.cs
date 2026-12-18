using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Quy tắc dùng chung của luồng đặt sân: tính tiền theo khung giờ, giờ mở cửa, giữ chỗ, doanh thu.</summary>
public class BookingRulesTests
{
    private static TimeSpan H(double hours) => TimeSpan.FromHours(hours);

    private static TimeSlot Slot(int id, double start, double end, decimal price) =>
        new() { Id = id, StartTime = H(start), EndTime = H(end), Price = price };

    // ===== Tính tiền =====

    [Fact]
    public void CalculatePrice_KhongCoKhungGia_KhongBan()
    {
        // Không tự áp giá mặc định: chưa có bảng giá thì không đặt được
        Assert.Null(BookingRules.CalculatePrice(Array.Empty<TimeSlot>(), H(8), H(9)));
        Assert.NotNull(BookingRules.UnpricedError("Sân 1", Array.Empty<TimeSlot>(), H(8), H(9)));
    }

    [Fact]
    public void CalculatePrice_VatQuaHaiKhungGia_CongDungTungDoan()
    {
        var slots = new[] { Slot(1, 16, 17, 100_000), Slot(2, 17, 22, 250_000) };
        Assert.Equal(350_000m, BookingRules.CalculatePrice(slots, H(16), H(18))!.Value);
    }

    [Fact]
    public void CalculatePrice_KhungChongNhau_KhungThemSauDuocUuTien_KhongTinhHaiLan()
    {
        // 18–19 bị 2 khung phủ: chỉ tính khung Id lớn hơn (300k), 19–20 tính khung thường (100k)
        var slots = new[] { Slot(1, 6, 22, 100_000), Slot(2, 17, 19, 300_000) };
        Assert.Equal(400_000m, BookingRules.CalculatePrice(slots, H(18), H(20))!.Value);
    }

    [Fact]
    public void CalculatePrice_LeGio_TinhTheoTyLe()
    {
        var slots = new[] { Slot(1, 6, 22, 200_000) };
        Assert.Equal(300_000m, BookingRules.CalculatePrice(slots, H(10), H(11.5))!.Value);
    }

    [Fact]
    public void CalculatePrice_MotPhanChuaCoGia_CaDonKhongBan()
    {
        var slots = new[] { Slot(1, 6, 10, 100_000) };
        Assert.Null(BookingRules.CalculatePrice(slots, H(9), H(11)));
        Assert.Equal(new[] { (H(10), H(11)) }, BookingRules.UnpricedSegments(slots, H(9), H(11)));
    }

    [Fact]
    public void UnpricedSegments_GopCacDoanLienNhau_BoQuaDoanDaCoGia()
    {
        var slots = new[] { Slot(1, 8, 9, 100_000), Slot(2, 12, 13, 100_000) };
        Assert.Equal(new[] { (H(6), H(8)), (H(9), H(12)), (H(13), H(14)) }, BookingRules.UnpricedSegments(slots, H(6), H(14)));
        Assert.Equal("06:00–08:00, 09:00–12:00, 13:00–14:00", BookingRules.RangesText(BookingRules.UnpricedSegments(slots, H(6), H(14))));
    }

    [Fact]
    public void UnpricedOpenHours_BaoKhoangMoCuaChuaCoGia()
    {
        // Cụm sân mở 05:30–22:30 nhưng bảng giá chỉ phủ 06:00–22:00
        var facility = new Facility { OpeningTime = H(5.5), ClosingTime = H(22.5) };
        var slots = new[] { Slot(1, 6, 22, 200_000) };
        Assert.Equal(new[] { (H(5.5), H(6)), (H(22), H(22.5)) }, BookingRules.UnpricedOpenHours(facility, slots));
    }

    [Fact]
    public void CalculatePrice_GioKetThucKhongSauGioBatDau_BangKhong()
    {
        Assert.Equal(0m, BookingRules.CalculatePrice(Array.Empty<TimeSlot>(), H(10), H(10))!.Value);
    }

    // ===== Giờ hoạt động =====

    [Fact]
    public void OpenSegments_SanBinhThuong_MotDoan()
    {
        var segments = BookingRules.OpenSegments(H(6), H(23));
        Assert.Equal(new[] { (H(6), H(23)) }, segments);
    }

    [Fact]
    public void OpenSegments_SanMoQuaDem_HaiDoanTruocVaSauNuaDem()
    {
        var segments = BookingRules.OpenSegments(H(16), H(2));
        Assert.Equal(new[] { (H(0), H(2)), (H(16), BookingRules.EndOfDay) }, segments);
    }

    [Fact]
    public void OpenSegments_DongCuaLuc0Gio_MotDoanToi24Gio()
    {
        var segments = BookingRules.OpenSegments(H(16), TimeSpan.Zero);
        Assert.Equal(new[] { (H(16), BookingRules.EndOfDay) }, segments);
    }

    [Fact]
    public void OpenSegments_GioMoBangGioDong_Mo24Tren24()
    {
        var segments = BookingRules.OpenSegments(H(6), H(6));
        Assert.Equal(new[] { (H(0), H(6)), (H(6), BookingRules.EndOfDay) }, segments);
    }

    [Theory]
    [InlineData(0, 1, true)]     // phần kéo dài của đêm hôm trước
    [InlineData(23, 24, true)]   // khung cuối ngày
    [InlineData(3, 4, false)]    // sân đang đóng cửa
    [InlineData(1, 3, false)]    // vượt quá giờ đóng 02:00
    public void IsWithinOpenHours_SanMoQuaDem(double start, double end, bool expected)
    {
        var facility = new Facility { OpeningTime = H(16), ClosingTime = H(2) };
        Assert.Equal(expected, BookingRules.IsWithinOpenHours(facility, H(start), H(end)));
    }

    [Fact]
    public void HourBlocks_BlockCuoiNganHonMotTieng()
    {
        var facility = new Facility { OpeningTime = H(6), ClosingTime = H(22.5) };
        var blocks = BookingRules.HourBlocks(facility);

        Assert.Equal(17, blocks.Count);
        Assert.Equal((H(6), H(7)), blocks[0]);
        Assert.Equal((H(22), H(22.5)), blocks[^1]);
    }

    // ===== Đọc / hiển thị giờ =====

    [Fact]
    public void TryParseHm_ChapNhan24Gio()
    {
        Assert.True(BookingRules.TryParseHm("24:00", out var value));
        Assert.Equal(BookingRules.EndOfDay, value);
    }

    [Theory]
    [InlineData("07:30", true)]
    [InlineData("25:00", false)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParseHm_KiemTraDinhDang(string? input, bool expected)
    {
        Assert.Equal(expected, BookingRules.TryParseHm(input, out _));
    }

    [Fact]
    public void Hm_HienThiMoc24GioDungDang()
    {
        Assert.Equal("24:00", BookingRules.Hm(BookingRules.EndOfDay));
        Assert.Equal("07:05", BookingRules.Hm(new TimeSpan(7, 5, 0)));
    }

    // ===== Giữ chỗ =====

    [Fact]
    public void GiuCho_QuaHan_KhongConChiemKhungGio()
    {
        var now = new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Utc);
        var booking = new Booking
        {
            Status = BookingStatus.Pending,
            PaymentStatus = PaymentStatus.Unpaid,
            CreatedAt = now.AddMinutes(-(BookingRules.HoldMinutes + 1))
        };

        Assert.True(BookingRules.IsHoldExpired(booking, now));
        Assert.False(BookingRules.IsActiveNow(booking, now));
        Assert.False(BookingRules.IsActive(BookingRules.HoldThreshold(now)).Compile()(booking));
    }

    [Fact]
    public void GiuCho_ConHan_VanChiemKhungGio()
    {
        var now = new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Utc);
        var booking = new Booking
        {
            Status = BookingStatus.Pending,
            PaymentStatus = PaymentStatus.Unpaid,
            CreatedAt = now.AddMinutes(-5)
        };

        Assert.False(BookingRules.IsHoldExpired(booking, now));
        Assert.True(BookingRules.IsActive(BookingRules.HoldThreshold(now)).Compile()(booking));
    }

    [Fact]
    public void DonDaHuy_KhongChiemKhungGio()
    {
        var now = DateTime.UtcNow;
        var booking = new Booking { Status = BookingStatus.Cancelled, PaymentStatus = PaymentStatus.Paid, CreatedAt = now };
        Assert.False(BookingRules.IsActive(BookingRules.HoldThreshold(now)).Compile()(booking));
    }

    // ===== Doanh thu =====

    [Theory]
    [InlineData(BookingStatus.Confirmed, PaymentStatus.Paid, null, 200_000)]          // đã trả, còn hiệu lực
    [InlineData(BookingStatus.Cancelled, PaymentStatus.Paid, 0, 200_000)]             // hủy sát giờ, không hoàn
    [InlineData(BookingStatus.Cancelled, PaymentStatus.Refunded, 100_000, 100_000)]   // hoàn 50%
    [InlineData(BookingStatus.Cancelled, PaymentStatus.Refunded, 200_000, 0)]         // hoàn 100%
    [InlineData(BookingStatus.Pending, PaymentStatus.Unpaid, null, 0)]                // chưa trả tiền
    public void RevenueOf_TinhDungPhanTienChuSanGiuLai(BookingStatus status, PaymentStatus payment, int? refund, int expected)
    {
        var booking = new Booking { Status = status, PaymentStatus = payment, TotalAmount = 200_000, RefundAmount = refund };
        Assert.Equal((decimal)expected, BookingRules.RevenueOf(booking));
    }

    // ===== Đánh giá =====

    [Fact]
    public void CanReview_ChiSauKhiChoiXongVaDaThanhToan()
    {
        var now = new DateTime(2026, 1, 10, 10, 0, 0);
        Booking Make(Action<Booking>? change = null)
        {
            var b = new Booking
            {
                BookingDate = new DateOnly(2026, 1, 10),
                StartTime = H(8),
                EndTime = H(9),
                Status = BookingStatus.Confirmed,
                PaymentStatus = PaymentStatus.Paid
            };
            change?.Invoke(b);
            return b;
        }

        Assert.True(BookingRules.CanReview(Make(), now));
        Assert.False(BookingRules.CanReview(Make(b => b.IsCounterBooking = true), now));
        Assert.False(BookingRules.CanReview(Make(b => b.Status = BookingStatus.Cancelled), now));
        Assert.False(BookingRules.CanReview(Make(b => b.PaymentStatus = PaymentStatus.Unpaid), now));
        Assert.False(BookingRules.CanReview(Make(b => b.EndTime = H(11)), now)); // chưa hết giờ chơi
    }

    [Fact]
    public void RefundAmountFor_LamTronXuongToiDong()
    {
        Assert.Equal(75_000m, BookingRules.RefundAmountFor(150_001m, 50));
        Assert.Equal(150_001m, BookingRules.RefundAmountFor(150_001m, 100));
    }
}
