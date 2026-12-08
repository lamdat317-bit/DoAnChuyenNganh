using DACN.Data;
using DACN.Models;
using DACN.Services;
using Microsoft.EntityFrameworkCore;

namespace DACN.Tests;

/// <summary>Gỡ / khôi phục đánh giá: lý do gỡ, đánh dấu đã gỡ, và bộ lọc chung ẩn đánh giá đã gỡ khỏi mọi truy vấn.</summary>
public class ReviewRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n ")]
    public void LyDoTrong_LuuLaNull(string? reason)
        => Assert.Null(ReviewRules.NormalizeDeleteReason(reason));

    [Fact]
    public void LyDo_BoKhoangTrangThua()
        => Assert.Equal("Ngôn từ phản cảm, spam", ReviewRules.NormalizeDeleteReason("  Ngôn từ   phản cảm,\n spam  "));

    [Fact]
    public void LyDoQuaDai_CatConToiDa()
    {
        var reason = ReviewRules.NormalizeDeleteReason(new string('a', 500));
        Assert.Equal(ReviewRules.DeleteReasonMaxLength, reason!.Length);
    }

    [Fact]
    public void Go_RoiKhoiPhuc_GhiVaXoaThongTinGo()
    {
        var review = new Review { Id = 1, Rating = 1, Comment = "spam" };
        var at = new DateTime(2026, 12, 8, 13, 0, 0, DateTimeKind.Utc);

        ReviewRules.MarkDeleted(review, "manager-1", " Spam quảng cáo ", at);
        Assert.True(review.IsDeleted);
        Assert.Equal(at, review.DeletedAt);
        Assert.Equal("manager-1", review.DeletedById);
        Assert.Equal("Spam quảng cáo", review.DeleteReason);

        ReviewRules.Restore(review);
        Assert.False(review.IsDeleted);
        Assert.Null(review.DeletedById);
        Assert.Null(review.DeleteReason);
        Assert.Equal("spam", review.Comment); // nội dung đánh giá giữ nguyên
    }

    [Fact]
    public void DbContext_TuAnDanhGiaDaGo_KhoiMoiTruyVan()
    {
        // Chỉ dựng model EF, không kết nối SQL Server
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=(localdb)\\khong-ket-noi;Database=Test;Trusted_Connection=True").Options;
        using var db = new ApplicationDbContext(options);

        var filter = db.Model.FindEntityType(typeof(Review))!.GetQueryFilter();
        Assert.NotNull(filter);
        var visible = (Func<Review, bool>)filter!.Compile();

        Assert.True(visible(new Review()));
        Assert.False(visible(new Review { DeletedAt = DateTime.UtcNow }));
    }
}
