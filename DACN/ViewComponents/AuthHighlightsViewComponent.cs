using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DACN.ViewComponents
{
    public record AuthHighlights(int Facilities, int Cities, IReadOnlyList<string> Sports);

    /// <summary>Số liệu thật hiển thị ở cột trái trang Đăng nhập: số cụm sân đang mở, số tỉnh / thành, các môn thể thao.</summary>
    public class AuthHighlightsViewComponent : ViewComponent
    {
        private readonly ApplicationDbContext _db;

        public AuthHighlightsViewComponent(ApplicationDbContext db) => _db = db;

        public async Task<IViewComponentResult> InvokeAsync()
        {
            var approved = _db.Facilities.AsNoTracking().Where(f => f.ApprovalStatus == FacilityApprovalStatus.Approved);
            var facilities = await approved.CountAsync();
            var cities = await approved.Where(f => f.CityId != null).Select(f => f.CityId).Distinct().CountAsync();
            var sports = await approved.Select(f => f.SportType!.Name).Distinct().OrderBy(n => n).ToListAsync();
            return View(new AuthHighlights(facilities, cities, sports));
        }
    }
}
