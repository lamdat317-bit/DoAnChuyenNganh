using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Quy tắc trong vòng đời đơn: đặt online, chuyển trạng thái, soát vé, khách không đến, đổi ý sau khi trả tiền.</summary>
public class BookingFlowRulesTests
{
    private static readonly DateTime Now = new(2026, 1, 10, 18, 30, 0); // đang giữa ô 18:00–19:00
    private static readonly DateOnly Today = new(2026, 1, 10);

    private static TimeSpan H(double hours) => TimeSpan.FromHours(hours);
    private static readonly Facility San = new() { OpeningTime = H(6), ClosingTime = H(22) };

    private static Booking Don(double start = 18, double end = 19, int dayOffset = 0,
        BookingStatus status = BookingStatus.Confirmed, PaymentStatus payment = PaymentStatus.Paid) => new()
    {
        Id = 1,
        BookingDate = Today.AddDays(dayOffset),
        StartTime = H(start),
        EndTime = H(end),
        TotalAmount = 200_000m,
        Status = status,
        PaymentStatus = payment
    };

    // ===== Đặt online =====

    [Theory]
    [InlineData(19, 20, true)]        // 1 ô
    [InlineData(19, 21, true)]        // 2 ô liền nhau
    [InlineData(19.5, 20, false)]     // bắt đầu giữa ô
    [InlineData(19, 19.5, false)]     // kết thúc giữa ô
    [InlineData(19, 19.0167, false)]  // đặt 1 phút để khóa cả ô
    public void DatOnline_PhaiTrungMepOGio(double start, double end, bool ok)
    {
        Assert.Equal(ok, BookingRules.OnlineSlotError(San, Today, H(start), H(end), Now) == null);
    }

    [Fact]
    public void DatOnline_OGioDaBatDau_KhongNhan()
    {
        Assert.NotNull(BookingRules.OnlineSlotError(San, Today, H(18), H(19), Now));
        Assert.Null(BookingRules.OnlineSlotError(San, Today.AddDays(1), H(18), H(19), Now)); // cùng giờ ngày mai thì được
    }

    [Fact]
    public void DatOnline_OCuoiNganHonMotTieng_VanDatDuoc()
    {
        var san = new Facility { OpeningTime = H(6), ClosingTime = H(22.5) };
        Assert.Null(BookingRules.OnlineSlotError(san, Today, H(22), H(22.5), Now));
    }

    [Fact]
    public void NhaSan_TreHonHanThanhToan()
    {
        // Đơn vừa quá hạn thanh toán vài giây: không trả tiền được nữa nhưng sân chưa mở cho người khác
        var utcNow = new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Utc);
        var don = new Booking
        {
            Status = BookingStatus.Pending,
            PaymentStatus = PaymentStatus.Unpaid,
            CreatedAt = utcNow.AddMinutes(-BookingRules.HoldMinutes).AddSeconds(-10)
        };
        Assert.True(BookingRules.IsHoldExpired(don, utcNow));
        Assert.True(BookingRules.IsActive(BookingRules.SlotReleaseThreshold(utcNow)).Compile()(don));
    }

    // ===== Chuyển trạng thái =====

    [Theory]
    [InlineData(BookingStatus.Pending, BookingStatus.Confirmed, true)]
    [InlineData(BookingStatus.Pending, BookingStatus.Completed, false)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Completed, true)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Pending, false)]
    [InlineData(BookingStatus.Completed, BookingStatus.Pending, false)]
    [InlineData(BookingStatus.Completed, BookingStatus.Cancelled, false)]
    [InlineData(BookingStatus.Cancelled, BookingStatus.Confirmed, true)]  // mở lại đơn hủy nhầm
    [InlineData(BookingStatus.Cancelled, BookingStatus.Completed, false)]
    [InlineData(BookingStatus.Confirmed, (BookingStatus)99, false)]       // giá trị gửi bừa từ form
    public void ChuyenTrangThai_ChiCacBuocHopLe(BookingStatus from, BookingStatus to, bool ok)
    {
        Assert.Equal(ok, BookingRules.CanChangeStatus(from, to));
    }

    // ===== Soát vé =====

    [Theory]
    [InlineData(0, true)]    // đúng ngày
    [InlineData(1, false)]   // vé ngày mai
    [InlineData(-1, false)]  // vé hôm qua
    public void SoatVe_ChiTrongNgayChoi(int dayOffset, bool ok)
    {
        Assert.Equal(ok, BookingRules.GetCheckInBlockReason(Don(dayOffset: dayOffset), Now) == null);
    }

    [Fact]
    public void SoatVe_CaSauNuaDem_DuocVaoSomTruocMotTieng()
    {
        var don = Don(start: 0, end: 1, dayOffset: 1);
        Assert.Null(BookingRules.GetCheckInBlockReason(don, Today.ToDateTime(new TimeOnly(23, 30))));
        Assert.NotNull(BookingRules.GetCheckInBlockReason(don, Today.ToDateTime(new TimeOnly(22, 30))));
    }

    [Fact]
    public void SoatVe_DonHuyHoacDaSoat_KhongDuoc()
    {
        Assert.NotNull(BookingRules.GetCheckInBlockReason(Don(status: BookingStatus.Cancelled), Now));
        var daSoat = Don();
        daSoat.CheckedInAt = DateTime.UtcNow;
        Assert.NotNull(BookingRules.GetCheckInBlockReason(daSoat, Now));
    }

    [Fact]
    public void DaSoatVe_KhachKhongTuHuyDuoc()
    {
        var don = Don(start: 20, end: 21);
        Assert.Null(BookingRules.GetCustomerCancelBlockReason(don, Now));
        don.CheckedInAt = DateTime.UtcNow;
        Assert.NotNull(BookingRules.GetCustomerCancelBlockReason(don, Now));
    }

    // ===== Khách không đến =====

    [Fact]
    public void KhongDen_ChiSauGioBatDau15Phut()
    {
        Assert.Null(BookingRules.GetNoShowBlockReason(Don(start: 18), Now));          // đã 30 phút
        Assert.NotNull(BookingRules.GetNoShowBlockReason(Don(start: 18.4), Now));     // mới 6 phút
        Assert.NotNull(BookingRules.GetNoShowBlockReason(Don(start: 20, end: 21), Now));
    }

    [Theory]
    [InlineData(BookingStatus.Confirmed, PaymentStatus.Unpaid, true)]
    [InlineData(BookingStatus.Completed, PaymentStatus.Paid, true)]      // job nền đã tự chuyển Hoàn thành
    [InlineData(BookingStatus.Pending, PaymentStatus.Unpaid, false)]
    [InlineData(BookingStatus.Cancelled, PaymentStatus.Refunded, false)]
    [InlineData(BookingStatus.Confirmed, PaymentStatus.RefundPending, false)]   // đang chờ hoàn tiền: xử lý tiền trước
    public void KhongDen_TheoTrangThaiDon(BookingStatus status, PaymentStatus payment, bool ok)
    {
        Assert.Equal(ok, BookingRules.GetNoShowBlockReason(Don(status: status, payment: payment), Now) == null);
    }

    [Fact]
    public void KhongDen_KhongDanhGiaDuoc_NhungVanTinhDoanhThu()
    {
        var don = Don(dayOffset: -1, status: BookingStatus.Completed);
        Assert.True(BookingRules.CanReview(don, Now));
        don.NoShowAt = DateTime.UtcNow;
        Assert.False(BookingRules.CanReview(don, Now));
        Assert.Equal(200_000m, BookingRules.RevenueOf(don));
    }

    // ===== Đổi ý ngay sau khi trả tiền =====

    [Theory]
    [InlineData(2.0, 5.0, 100)]    // đặt sát giờ, hủy sau 5 phút: hoàn đủ
    [InlineData(2.0, 10.0, 100)]
    [InlineData(2.0, 10.5, 0)]     // quá 10 phút: theo mốc giờ như thường
    [InlineData(8.0, 30.0, 50)]
    [InlineData(2.0, null, 0)]
    public void DoiYSauKhiTraTien(double hoursBefore, double? minutesSincePaid, int expected)
    {
        Assert.Equal(expected, PaymentPolicy.RefundPercent(hoursBefore, minutesSincePaid));
    }

    // ===== Số lượng dịch vụ =====

    [Theory]
    [InlineData(5, 3, 3)]
    [InlineData(5, 0, 1)]
    [InlineData(5, -4, 1)]
    [InlineData(5, 9999, BookingRules.MaxServiceQuantity)]
    [InlineData(6, 3, 1)] // không gửi số lượng của dịch vụ 5
    public void SoLuongDichVu_NamTrongGioiHan(int key, int sent, int expected)
    {
        Assert.Equal(expected, BookingRules.ServiceQuantity(new Dictionary<int, int> { [key] = sent }, 5));
        Assert.Equal(1, BookingRules.ServiceQuantity(null, 5));
    }
}
