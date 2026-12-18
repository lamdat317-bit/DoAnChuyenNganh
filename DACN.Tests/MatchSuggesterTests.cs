using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Thuật toán ghép kèo tự động (lọc cứng + chấm điểm) và quy tắc số người đội khách.</summary>
public class MatchSuggesterTests
{
    private const int Football = 1, Badminton = 2;
    private const int HoChiMinh = 79, HaNoi = 1;

    private static readonly MatchProfile Me = new(Football, "Bóng đá", HoChiMinh, "TP. Hồ Chí Minh", 19, MatchSkillLevel.Intermediate, 10);

    private static int _id;

    private static MatchPost Post(int sport = Football, MatchSkillLevel skill = MatchSkillLevel.Intermediate, int? city = HoChiMinh,
        int hour = 19, bool hasBooking = true, int daysAhead = 1) => new()
        {
            Id = ++_id,
            SportTypeId = sport,
            SkillLevel = skill,
            Facility = city.HasValue ? new Facility { CityId = city } : null,
            BookingId = hasBooking ? 1 : null,
            MatchDate = new DateOnly(2026, 1, 10).AddDays(daysAhead),
            StartTime = TimeSpan.FromHours(hour),
            EndTime = TimeSpan.FromHours(hour + 1)
        };

    [Fact]
    public void KeoKhopHoanToan_DuocDiemToiDa()
    {
        var s = MatchSuggester.Score(Post(), Me);
        Assert.Equal(100, s.Score);
        Assert.Equal(5, s.Reasons.Count);
    }

    [Fact]
    public void KhacMon_BiLoai()
    {
        Assert.False(MatchSuggester.Eligible(Post(sport: Badminton), Me));
        Assert.Empty(MatchSuggester.Rank(new[] { Post(sport: Badminton) }, Me));
    }

    [Theory]
    [InlineData(MatchSkillLevel.Beginner, MatchSkillLevel.Advanced, false)]   // lệch 2 bậc: loại
    [InlineData(MatchSkillLevel.Beginner, MatchSkillLevel.Intermediate, true)] // lệch 1 bậc: được
    [InlineData(MatchSkillLevel.All, MatchSkillLevel.Advanced, true)]          // kèo nhận mọi trình độ
    [InlineData(MatchSkillLevel.Advanced, MatchSkillLevel.All, true)]          // người chưa rõ trình độ
    public void TrinhDo_LechQuaMotBac_BiLoai(MatchSkillLevel post, MatchSkillLevel me, bool expected)
    {
        Assert.Equal(expected, MatchSuggester.SkillCompatible(post, me));
    }

    [Fact]
    public void XepHang_TheoDiem_RoiTheoGioDienRa()
    {
        var farAway = Post(city: HaNoi);                          // 80 điểm
        var perfectLater = Post(daysAhead: 3);                    // 100 điểm
        var perfectSooner = Post(daysAhead: 2);                   // 100 điểm, diễn ra sớm hơn
        var noCourt = Post(hasBooking: false);                    // 95 điểm

        var ranked = MatchSuggester.Rank(new[] { farAway, perfectLater, noCourt, perfectSooner }, Me);

        Assert.Equal(new[] { perfectSooner.Id, perfectLater.Id, noCourt.Id, farAway.Id }, ranked.Select(r => r.Post.Id));
    }

    [Fact]
    public void ChuaCoLichSu_VanGoiYMoiMon_UuTienKeoCoSan()
    {
        var withCourt = Post(sport: Badminton, daysAhead: 5);
        var withoutCourt = Post(hasBooking: false, daysAhead: 1);

        var ranked = MatchSuggester.Rank(new[] { withoutCourt, withCourt }, MatchProfile.Empty);

        Assert.Equal(2, ranked.Count);
        Assert.Equal(withCourt.Id, ranked[0].Post.Id);
    }

    [Fact]
    public void GioGanKhungQuenChoi_DuocCongDiem()
    {
        Assert.Contains(MatchSuggester.Score(Post(hour: 20), Me).Reasons, r => r.Contains("khung giờ"));
        Assert.DoesNotContain(MatchSuggester.Score(Post(hour: 21), Me).Reasons, r => r.Contains("khung giờ"));
    }

    [Fact]
    public void Mode_LayGiaTriNhieuNhat_HoaThiLayGiaTriMoiHon()
    {
        Assert.Equal(2, MatchSuggester.Mode(new[] { 1, 2, 2, 3 }));
        Assert.Equal(5, MatchSuggester.Mode(new[] { 5, 4 }));   // hòa: lấy phần tử đứng trước (mới hơn)
        Assert.Null(MatchSuggester.Mode(Array.Empty<int>()));
    }

    [Theory]
    [InlineData(7, 14, 7, true)]
    [InlineData(7, 14, 6, true)]    // bóng đá thiếu 1 người vẫn đá được
    [InlineData(7, 14, 8, true)]
    [InlineData(7, 14, 3, false)]   // 7 đấu 3: không nhận
    [InlineData(2, 4, 2, true)]     // cầu lông đôi phải đúng 2 người
    [InlineData(2, 4, 1, false)]
    [InlineData(2, 4, 3, false)]
    public void SoNguoiDoiKhach_PhaiXapXiYeuCau(int home, int total, int teamSize, bool ok)
    {
        var post = new MatchPost { PostType = MatchPostType.FindOpponent, CurrentSlots = home, TotalSlots = total };
        Assert.Equal(ok, post.TeamSizeError(teamSize) == null);
    }

    [Fact]
    public void SoNguoiDoiKhach_BoTrong_BaoLoi()
    {
        var post = new MatchPost { PostType = MatchPostType.FindOpponent, CurrentSlots = 5, TotalSlots = 10 };
        Assert.NotNull(post.TeamSizeError(null));
        Assert.NotNull(post.TeamSizeError(0));
    }
}
