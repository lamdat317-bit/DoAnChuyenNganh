using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.Enums;
using DACN.Models.ViewModels;
using DACN.Repositories;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    public class FacilityService : IFacilityService
    {
        private readonly IUnitOfWork _unitOfWork;

        public FacilityService(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        public async Task<HomeViewModel> GetHomeDataAsync()
        {
            var sportTypes = await _unitOfWork.SportTypes.Query()
                .Include(s => s.Facilities)
                    .ThenInclude(f => f.Courts)
                .ToListAsync();

            var sportTypeDtos = sportTypes.Select(s => new SportTypeSummaryDto
            {
                Id = s.Id,
                Name = s.Name,
                IconCss = s.IconCss ?? "bi bi-activity",
                FacilityCount = s.Facilities.Count,
                CourtCount = s.Facilities.SelectMany(f => f.Courts).Count()
            }).ToList();

            var facilities = await _unitOfWork.Facilities.Query()
                .Where(f => f.ApprovalStatus == FacilityApprovalStatus.Approved)
                .Include(f => f.SportType)
                .Include(f => f.City)
                .Include(f => f.Courts)
                    .ThenInclude(c => c.TimeSlots)
                .Include(f => f.Reviews)
                .OrderByDescending(f => f.Reviews.Count)
                .ThenBy(f => f.Id)
                .Take(6)
                // Nạp sân con, khung giờ, đánh giá bằng các câu lệnh riêng: gộp 1 câu thì số dòng nhân với nhau
                .AsNoTracking()
                .AsSplitQuery()
                .ToListAsync();

            var covers = await GetCoverMapAsync(facilities.Select(f => f.Id));

            var facilityCards = facilities.Select(f =>
            {
                var allSlots = f.Courts.SelectMany(c => c.TimeSlots).ToList();
                decimal minPrice = allSlots.Any() ? allSlots.Min(s => s.Price) : 0m; // 0 = chưa có bảng giá
                decimal maxPrice = allSlots.Any() ? allSlots.Max(s => s.Price) : 0m;

                return new FacilityCardDto
                {
                    Id = f.Id,
                    Name = f.Name,
                    Address = f.Address,
                    SportTypeName = f.SportType?.Name ?? "Thể thao",
                    IconCss = f.SportType?.IconCss,
                    CityName = f.City?.Name,
                    DistrictName = f.DistrictName,
                    ImageUrl = covers.TryGetValue(f.Id, out var coverId) ? PhotoUrl(coverId) : GetSportCoverImage(f.SportType?.Name, f.Id),
                    CourtCount = f.Courts.Count,
                    FirstCourtId = f.Courts.FirstOrDefault(c => c.IsActive)?.Id ?? f.Courts.FirstOrDefault()?.Id ?? 0,
                    MinPrice = minPrice,
                    MaxPrice = maxPrice,
                    OpeningHours = BookingRules.OpenHoursText(f),
                    Latitude = f.Latitude,
                    Longitude = f.Longitude,
                    ReviewCount = f.Reviews.Count,
                    AverageRating = f.Reviews.Count > 0 ? Math.Round(f.Reviews.Average(r => r.Rating), 1) : 0
                };
            }).ToList();

            var totalCourts = await _unitOfWork.Courts.Query().CountAsync(c => c.IsActive);
            var today = DateOnly.FromDateTime(VnTime.Today);
            var todayBookings = await _unitOfWork.Bookings.Query().CountAsync(b => b.BookingDate == today);

            var hotMatches = await _unitOfWork.MatchPosts.Query()
                .Include(p => p.SportType)
                .Include(p => p.Creator)
                // Cùng điều kiện với trang Ghép đội: kèo đã qua giờ bắt đầu tự ẩn
                .NotStarted()
                .Where(p => p.Status == Models.Enums.MatchPostStatus.Open)
                .OrderByDescending(p => p.CreatedAt)
                .Take(4)
                .Select(p => new MatchPostCardDto
                {
                    Id = p.Id,
                    Title = p.Title,
                    SportName = p.SportType != null ? p.SportType.Name : "Thể thao",
                    SportIconCss = p.SportType != null ? p.SportType.IconCss : "bi bi-activity",
                    VenueName = p.VenueName,
                    VenueAddress = p.VenueAddress,
                    PostType = p.PostType,
                    MatchDate = p.MatchDate,
                    StartTime = p.StartTime,
                    EndTime = p.EndTime,
                    SkillLevel = p.SkillLevel,
                    TotalSlots = p.TotalSlots,
                    CurrentSlots = p.CurrentSlots,
                    CostPerPerson = p.CostPerPerson,
                    CostSharingNote = p.CostSharingNote,
                    Status = p.Status,
                    CreatorName = p.Creator != null ? p.Creator.FullName : "Đội trưởng",
                    CreatedAt = p.CreatedAt,
                    TeamName = p.TeamName
                })
                .ToListAsync();

            return new HomeViewModel
            {
                SportTypes = sportTypeDtos,
                FeaturedFacilities = facilityCards,
                HotMatches = hotMatches,
                TotalCourtsAvailable = totalCourts,
                TotalBookingsToday = todayBookings
            };
        }

        // Bộ ảnh bìa theo môn (Unsplash). Mỗi cụm sân chọn 1 ảnh theo Id để danh sách không bị trùng ảnh.
        private static readonly string[] FootballCovers =
        {
            "1574629810360-7efbbe195018", "1551958219-acbc608c6377", "1431324155629-1a6deb1dec8d",
            "1579952363873-27f3bade9f55", "1459865264687-595d652de67e", "1575361204480-aadea25e6e68", "1529900748604-07564a03e7a6"
        };
        private static readonly string[] PickleballCovers = { "1622163642998-1ea32b0bbc67", "1693142518820-78d7a05f1546" };
        private static readonly string[] BadmintonCovers = { "1626224583764-f87db24ac4ea", "1521537634581-0dced2fee2ef", "1599474924187-334a4ae5bd3c", "1626721105368-a69248e93b32", "1617696618050-b0fef0c666af", "1559369064-c4d65141e408" };
        private static readonly string[] TennisCovers =
        {
            "1595435934249-5df7ed86e1c0", "1554068865-24cecd4e34b8", "1622279457486-62dcc4a431d6", "1542144582-1ba00456b5e3", "1560012057-4372e14c5085", "1617883861744-13b534e3b928", "1558365849-6ebd8b0454b2"
        };

        /// <summary>Đường dẫn ảnh do chủ sân tải lên.</summary>
        public static string PhotoUrl(int imageId) => $"/Booking/FacilityImage/{imageId}";

        /// <summary>
        /// Ảnh bìa (Id ảnh) của từng cụm sân: ưu tiên ảnh được đánh dấu bìa, sau đó ảnh đầu tiên.
        /// Chỉ đọc Id, không đọc dữ liệu ảnh.
        /// </summary>
        private async Task<Dictionary<int, int>> GetCoverMapAsync(IEnumerable<int> facilityIds)
        {
            var ids = facilityIds.ToList();
            if (ids.Count == 0) return new Dictionary<int, int>();
            var rows = await _unitOfWork.Context.FacilityImages
                .Where(i => ids.Contains(i.FacilityId))
                .Select(i => new { i.Id, i.FacilityId, i.IsCover, i.SortOrder })
                .ToListAsync();
            return rows
                .GroupBy(r => r.FacilityId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.IsCover).ThenBy(r => r.SortOrder).ThenBy(r => r.Id).First().Id);
        }

        public static string GetSportCoverImage(string? sportName, int seed = 0)
        {
            static string Url(string id) => $"https://images.unsplash.com/photo-{id}?auto=format&fit=crop&w=900&q=80";
            static string Pick(string[] arr, int s) => Url(arr[Math.Abs(s) % arr.Length]);

            if (string.IsNullOrEmpty(sportName)) return Url("1529900748604-07564a03e7a6");

            var lower = sportName.ToLower();
            if (lower.Contains("bóng đá") || lower.Contains("football") || lower.Contains("soccer")) return Pick(FootballCovers, seed);
            if (lower.Contains("pickleball")) return Pick(PickleballCovers, seed);
            if (lower.Contains("cầu lông") || lower.Contains("badminton")) return Pick(BadmintonCovers, seed);
            if (lower.Contains("tennis") || lower.Contains("quần vợt")) return Pick(TennisCovers, seed);

            return Url("1529900748604-07564a03e7a6");
        }

        /// <summary>
        /// Tìm cụm sân. Toàn bộ lọc, sắp xếp, đếm và phân trang chạy trong SQL; chỉ đọc đúng các cột cần cho thẻ sân
        /// của trang hiện tại (không nạp mọi sân con, khung giá, đánh giá vào bộ nhớ như trước).
        /// Bản đồ cần mọi kết quả nên đọc thêm một truy vấn hẹp: Id, tên, tọa độ, giá thấp nhất.
        /// </summary>
        public async Task<FacilitySearchResult> SearchAsync(FacilitySearchQuery q)
        {
            var db = _unitOfWork.Context;
            var query = db.Facilities.AsNoTracking().Where(f => f.ApprovalStatus == FacilityApprovalStatus.Approved);

            if (q.Ids != null) query = query.Where(f => q.Ids.Contains(f.Id));
            if (q.SportTypeId is > 0) query = query.Where(f => f.SportTypeId == q.SportTypeId);
            if (q.CityId is > 0) query = query.Where(f => f.CityId == q.CityId);
            if (!string.IsNullOrWhiteSpace(q.Keyword))
            {
                // Cột nvarchar dùng collation không phân biệt hoa thường nên không cần ToLower (giữ được chỉ mục)
                var keyword = q.Keyword.Trim();
                query = query.Where(f => f.Name.Contains(keyword) || f.Address.Contains(keyword)
                                         || (f.DistrictName != null && f.DistrictName.Contains(keyword)));
            }

            // Khoảng giá: theo giá thấp nhất của cụm sân; cụm chưa có bảng giá không lọt vào khi có lọc giá
            if (q.MinPrice is > 0)
                query = query.Where(f => f.Courts.SelectMany(c => c.TimeSlots).Min(t => (decimal?)t.Price) >= q.MinPrice);
            if (q.MaxPrice is > 0)
                query = query.Where(f => f.Courts.SelectMany(c => c.TimeSlots).Min(t => (decimal?)t.Price) <= q.MaxPrice);

            if (q.HasFreeFilter) query = WhereHasFreeCourt(query, q.FreeDate!.Value, q.FreeFrom!.Value, q.FreeTo!.Value);

            var rows = query.Select(f => new
            {
                f.Id, f.Name, f.Address, f.DistrictName, f.Latitude, f.Longitude, f.OpeningTime, f.ClosingTime,
                SportName = f.SportType != null ? f.SportType.Name : null,
                IconCss = f.SportType != null ? f.SportType.IconCss : null,
                CityName = f.City != null ? f.City.Name : null,
                CourtCount = f.Courts.Count,
                FirstActiveCourtId = f.Courts.Where(c => c.IsActive).OrderBy(c => c.Id).Select(c => (int?)c.Id).FirstOrDefault(),
                FirstCourtId = f.Courts.OrderBy(c => c.Id).Select(c => (int?)c.Id).FirstOrDefault(),
                MinPrice = f.Courts.SelectMany(c => c.TimeSlots).Min(t => (decimal?)t.Price),
                MaxPrice = f.Courts.SelectMany(c => c.TimeSlots).Max(t => (decimal?)t.Price),
                ReviewCount = f.Reviews.Count(),
                AverageRating = f.Reviews.Average(r => (double?)r.Rating)
            });

            rows = (q.SortBy ?? "").ToLowerInvariant() switch
            {
                // Cụm chưa có giá luôn đứng cuối khi sắp theo giá
                "price_asc" => rows.OrderBy(r => r.MinPrice == null).ThenBy(r => r.MinPrice).ThenBy(r => r.Id),
                "price_desc" => rows.OrderBy(r => r.MinPrice == null).ThenByDescending(r => r.MinPrice).ThenBy(r => r.Id),
                "courts" => rows.OrderByDescending(r => r.CourtCount).ThenBy(r => r.Id),
                "rating" => rows.OrderByDescending(r => r.AverageRating ?? 0).ThenByDescending(r => r.ReviewCount).ThenBy(r => r.Id),
                _ => rows.OrderBy(r => r.Id)
            };

            int total = await rows.CountAsync();
            // Lọc theo danh sách Id (sân yêu thích) thì lấy hết trong 1 trang
            int pageSize = q.Ids != null ? Math.Max(1, q.Ids.Count) : Math.Clamp(q.PageSize, 1, 100);
            int totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
            int page = Math.Clamp(q.Page, 1, totalPages);

            var pageRows = await rows.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            var covers = await GetCoverMapAsync(pageRows.Select(r => r.Id));
            var items = pageRows.Select(r => new FacilityCardDto
            {
                Id = r.Id,
                Name = r.Name,
                Address = r.Address,
                SportTypeName = r.SportName ?? "Thể thao",
                IconCss = r.IconCss,
                CityName = r.CityName,
                DistrictName = r.DistrictName,
                ImageUrl = covers.TryGetValue(r.Id, out var coverId) ? PhotoUrl(coverId) : GetSportCoverImage(r.SportName, r.Id),
                CourtCount = r.CourtCount,
                FirstCourtId = r.FirstActiveCourtId ?? r.FirstCourtId ?? 0,
                MinPrice = r.MinPrice ?? 0m, // 0 = chưa có bảng giá
                MaxPrice = r.MaxPrice ?? 0m,
                OpeningHours = BookingRules.OpenHoursText(new Facility { OpeningTime = r.OpeningTime, ClosingTime = r.ClosingTime }),
                Latitude = r.Latitude,
                Longitude = r.Longitude,
                ReviewCount = r.ReviewCount,
                AverageRating = r.AverageRating.HasValue ? Math.Round(r.AverageRating.Value, 1) : 0
            }).ToList();

            var map = new List<FacilityMapPoint>();
            if (q.IncludeMap)
            {
                var points = await rows.Where(r => r.Latitude != null && r.Longitude != null)
                    .Select(r => new { r.Id, r.Name, r.Address, r.SportName, r.MinPrice, r.ReviewCount, r.AverageRating,
                        r.Latitude, r.Longitude, r.FirstActiveCourtId, r.FirstCourtId })
                    .ToListAsync();
                map = points.Where(p => FacilityMap.HasCoordinates(p.Latitude, p.Longitude))
                    .Select(p => new FacilityMapPoint(p.Id, p.Name, p.Address, p.SportName ?? "Thể thao", p.MinPrice ?? 0m,
                        p.ReviewCount > 0 ? p.AverageRating : null, p.Latitude!.Value, p.Longitude!.Value, p.FirstActiveCourtId ?? p.FirstCourtId ?? 0))
                    .ToList();
            }

            return new FacilitySearchResult(items, total, page, totalPages, map);
        }

        /// <summary>
        /// Chỉ giữ cụm sân còn ít nhất 1 sân con đặt được trọn khung [from, to) ngày <paramref name="date"/>:
        /// khung nằm trong giờ mở cửa, sân đang hoạt động, không có đơn còn hiệu lực hay lịch bảo trì trên chính sân
        /// đó hoặc sân dùng chung mặt sân (CourtLink), và bảng giá phủ kín khung giờ (cùng quy tắc với lúc đặt sân).
        /// </summary>
        private IQueryable<Facility> WhereHasFreeCourt(IQueryable<Facility> query, DateOnly date, TimeSpan from, TimeSpan to)
        {
            var db = _unitOfWork.Context;
            var startAt = BookingRules.At(date, from);
            var endAt = BookingRules.At(date, to);
            var bookings = db.Bookings
                .Where(BookingRules.IsActive(BookingRules.SlotReleaseThreshold(DateTime.UtcNow)))
                .Where(b => b.BookingDate == date && b.StartTime < to && b.EndTime > from);
            var maintenances = db.CourtMaintenances.Where(m => m.StartAt < endAt && m.EndAt > startAt);
            var links = db.CourtLinks;

            return query.Where(f =>
                (f.ClosingTime > f.OpeningTime
                    ? f.OpeningTime <= from && to <= f.ClosingTime
                    : from >= f.OpeningTime || to <= f.ClosingTime) // sân mở qua đêm
                && f.Courts.Any(c => c.IsActive
                    && !bookings.Any(b => b.CourtId == c.Id
                        || links.Any(l => (l.CourtId == c.Id && l.LinkedCourtId == b.CourtId) || (l.LinkedCourtId == c.Id && l.CourtId == b.CourtId)))
                    && !maintenances.Any(m => m.CourtId == c.Id
                        || links.Any(l => (l.CourtId == c.Id && l.LinkedCourtId == m.CourtId) || (l.LinkedCourtId == c.Id && l.CourtId == m.CourtId)))
                    // Bảng giá phủ kín [from, to): mốc "from" có giá, và mọi điểm kết thúc khung giá nằm giữa khoảng đều có khung khác nối tiếp
                    && c.TimeSlots.Any(t => t.StartTime <= from && t.EndTime > from)
                    && !c.TimeSlots.Any(e => e.EndTime > from && e.EndTime < to
                        && !c.TimeSlots.Any(t => t.StartTime <= e.EndTime && t.EndTime > e.EndTime))));
        }

        public async Task<List<Facility>> GetOwnerFacilitiesAsync(string ownerId)
        {
            return await _unitOfWork.Facilities.Query()
                .Include(f => f.SportType)
                .Include(f => f.Courts)
                .Where(f => f.OwnerId == ownerId)
                .ToListAsync();
        }

        public async Task<Facility?> GetFacilityDetailAsync(int facilityId)
        {
            return await _unitOfWork.Facilities.Query()
                .Include(f => f.SportType)
                .Include(f => f.Courts)
                    .ThenInclude(c => c.TimeSlots)
                .Include(f => f.Services)
                .Include(f => f.Owner)
                .Include(f => f.City)
                .Include(f => f.Reviews)
                    .ThenInclude(r => r.Customer)
                .AsSplitQuery()
                .FirstOrDefaultAsync(f => f.Id == facilityId);
        }
    }
}
