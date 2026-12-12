using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Sân ghép dùng chung mặt sân, quyền hủy của nhân viên, mở lại đơn, bỏ ghi nhận không đến, hạn thanh toán online.</summary>
public class StaffRulesAndSharedGroundTests
{
    private static readonly DateTime Now = new(2026, 1, 10, 18, 30, 0);
    private static readonly DateOnly Today = new(2026, 1, 10);

    private static Booking Don(double start = 20, double end = 21, int dayOffset = 0,
        BookingStatus status = BookingStatus.Confirmed, PaymentStatus payment = PaymentStatus.Paid) => new()
    {
        Id = 1,
        BookingDate = Today.AddDays(dayOffset),
        StartTime = TimeSpan.FromHours(start),
        EndTime = TimeSpan.FromHours(end),
        TotalAmount = 200_000m,
        Status = status,
        PaymentStatus = payment,
        CreatedAt = Now.ToUniversalTime()
    };

    // ===== Sân ghép: sân 8 (7 người) ghép từ sân 6 và sân 7 (5 người) =====

    private static readonly SharedCourtMap Ghep = new(new[] { CourtLink.Between(8, 6), CourtLink.Between(7, 8) });

    [Fact]
    public void SanGhep_LuuSoNhoTruoc()
    {
        var link = CourtLink.Between(8, 6);
        Assert.Equal((6, 8), (link.CourtId, link.LinkedCourtId));
    }

    [Theory]
    [InlineData(6, 8, true)]
    [InlineData(8, 6, true)]   // khai báo 1 chiều, hiểu 2 chiều
    [InlineData(8, 7, true)]
    [InlineData(6, 6, true)]
    [InlineData(6, 7, false)]  // 2 sân 5 cạnh nhau vẫn đá song song
    [InlineData(6, 9, false)]
    public void SanGhep_HaiSanCoChungMatSan(int a, int b, bool same) => Assert.Equal(same, Ghep.SameGround(a, b));

    [Fact]
    public void SanGhep_MoRongDanhSachSan()
    {
        Assert.Equal(new[] { 6, 7, 8 }, Ghep.Expand(new[] { 8 }).Order());
        Assert.Equal(new[] { 6, 8 }, Ghep.Expand(new[] { 6 }).Order()); // không kéo theo sân 7
        Assert.Equal(new[] { 9 }, Ghep.Expand(new[] { 9 }));
        Assert.Empty(SharedCourtMap.Empty.SharedWith(8));
    }

    // ===== Khách đã vào sân mà chưa trả tiền =====

    [Fact]
    public void DaVaoSan_KhongBiCoiLaGiuChoQuaHan()
    {
        var utcNow = DateTime.UtcNow;
        var don = Don(status: BookingStatus.Pending, payment: PaymentStatus.Unpaid);
        don.CreatedAt = utcNow.AddHours(-2);
        Assert.True(BookingRules.IsHoldExpired(don, utcNow));
        Assert.False(BookingRules.IsActiveNow(don, utcNow));

        don.CheckedInAt = utcNow.AddHours(-1);
        Assert.False(BookingRules.IsHoldExpired(don, utcNow));
        Assert.True(BookingRules.IsActiveNow(don, utcNow));
    }

    [Fact]
    public void SoatVe_DonHetHanGiuCho_KhongChoVao()
    {
        var don = Don(start: 18.5, end: 19.5, status: BookingStatus.Pending, payment: PaymentStatus.Unpaid);
        Assert.Null(BookingRules.GetCheckInBlockReason(don, Now));
        don.CreatedAt = Now.ToUniversalTime().AddHours(-2);
        Assert.NotNull(BookingRules.GetCheckInBlockReason(don, Now));
    }

    // ===== Nhân viên hủy đơn của khách =====

    [Theory]
    [InlineData(20, false, PaymentStatus.Paid, false, true)]     // chưa tới giờ
    [InlineData(18, false, PaymentStatus.Paid, false, false)]    // đã tới giờ, đã trả tiền: chỉ Chủ sân
    [InlineData(18, false, PaymentStatus.Paid, true, true)]
    [InlineData(18, false, PaymentStatus.Unpaid, false, true)]   // chưa trả tiền: không phải hoàn gì
    [InlineData(20, true, PaymentStatus.Paid, false, false)]     // khách đã vào sân
    [InlineData(20, true, PaymentStatus.Paid, true, true)]
    public void NhanVienHuyDon(double start, bool checkedIn, PaymentStatus payment, bool isOwner, bool ok)
    {
        var don = Don(start, start + 1, payment: payment);
        if (checkedIn) don.CheckedInAt = DateTime.UtcNow;
        Assert.Equal(ok, BookingRules.GetStaffCancelBlockReason(don, isOwner, Now) == null);
    }

    [Theory]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Completed)]
    public void NhanVienHuyDon_DonDaKetThuc_KhongAiHuyDuoc(BookingStatus status)
    {
        Assert.NotNull(BookingRules.GetStaffCancelBlockReason(Don(status: status), isOwner: true, Now));
    }

    // ===== Mở lại đơn đã hủy =====

    [Fact]
    public void MoLaiDon()
    {
        Booking Huy(double start = 20) => Don(start, start + 1, status: BookingStatus.Cancelled, payment: PaymentStatus.Unpaid);

        Assert.Null(BookingRules.GetReopenBlockReason(Huy(), cancelledByCustomer: false, Now));
        Assert.NotNull(BookingRules.GetReopenBlockReason(Huy(), cancelledByCustomer: true, Now));
        Assert.NotNull(BookingRules.GetReopenBlockReason(Huy(start: 17), cancelledByCustomer: false, Now)); // đã qua giờ chơi
        Assert.NotNull(BookingRules.GetReopenBlockReason(Don(), cancelledByCustomer: false, Now));          // chưa hủy

        var daHoan = Huy();
        daHoan.PaymentStatus = PaymentStatus.Refunded;
        Assert.NotNull(BookingRules.GetReopenBlockReason(daHoan, false, Now));

        var khongDen = Huy();
        khongDen.NoShowAt = DateTime.UtcNow;
        Assert.Contains("Bỏ ghi nhận", BookingRules.GetReopenBlockReason(khongDen, false, Now));
    }

    [Theory]
    [InlineData(true, PaymentStatus.Paid, true)]
    [InlineData(true, PaymentStatus.Unpaid, true)]
    [InlineData(true, PaymentStatus.Refunded, false)]
    [InlineData(true, PaymentStatus.RefundPending, false)]
    [InlineData(false, PaymentStatus.Paid, false)]
    public void BoGhiNhanKhongDen(bool noShow, PaymentStatus payment, bool ok)
    {
        var don = Don(payment: payment);
        don.NoShowAt = noShow ? DateTime.UtcNow : null;
        Assert.Equal(ok, BookingRules.GetUndoNoShowBlockReason(don) == null);
    }

    // ===== Hạn thanh toán online =====

    [Fact]
    public void HanThanhToan_LayMocDenTruoc()
    {
        var utcNow = Now.ToUniversalTime();
        Assert.Equal(BookingRules.HoldMinutes * 60, BookingRules.HoldRemainingSeconds(Don(), utcNow));
        Assert.Equal(5 * 60, BookingRules.HoldRemainingSeconds(Don(start: 18.5 + 5 / 60.0, end: 20), utcNow)); // 5 phút nữa tới giờ chơi
        Assert.Equal(0, BookingRules.HoldRemainingSeconds(Don(start: 18, end: 19), utcNow));
    }

    // ===== Lời nhắc, độ dài thông tin liên hệ =====

    [Theory]
    [InlineData(0, "hôm nay")]
    [InlineData(1, "ngày mai (11/01)")]
    [InlineData(2, "ngày 12/01")]
    public void NgayChoi_NoiTheoHomNay(int offset, string expected) =>
        Assert.Equal(expected, BookingRules.DayText(Today.AddDays(offset), Now));

    [Theory]
    [InlineData(100, 20, 500, true)]
    [InlineData(101, 20, 500, false)]
    [InlineData(100, 21, 500, false)]
    [InlineData(100, 20, 501, false)]
    public void ThongTinLienHe_KhongDaiHonCot(int name, int phone, int note, bool ok) =>
        Assert.Equal(ok, BookingRules.ContactError(new string('a', name), new string('0', phone), new string('b', note)) == null);

    [Fact]
    public void ThongTinLienHe_BoTrongVanHopLe() => Assert.Null(BookingRules.ContactError(null, null, null));
}
