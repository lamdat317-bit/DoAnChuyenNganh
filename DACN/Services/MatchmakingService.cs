using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.Enums;
using DACN.Repositories;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    public interface IMatchmakingService
    {
        /// <summary>Suy ra hồ sơ chơi (môn, khu vực, khung giờ, trình độ) từ lịch sử của người dùng.</summary>
        Task<MatchProfile> BuildProfileAsync(string userId);

        /// <summary>Gợi ý các kèo đang mở phù hợp nhất với người dùng (đã loại kèo trùng lịch của họ).</summary>
        Task<(MatchProfile Profile, List<MatchSuggestion> Suggestions)> SuggestAsync(string userId, int take = MatchSuggester.DefaultTake);
    }

    /// <summary>
    /// Ghép kèo tự động: lấy dữ liệu từ database rồi giao cho <see cref="MatchSuggester"/> (hàm thuần) chấm điểm.
    /// Nguồn hồ sơ: đơn đặt sân (12 tháng gần nhất), kèo đã tạo và kèo đã được nhận — mới nhất trước,
    /// nên khi hai môn / hai khu vực ngang nhau thì lấy cái chơi gần đây hơn.
    /// </summary>
    public class MatchmakingService : IMatchmakingService
    {
        /// <summary>Số kèo tối đa đưa vào chấm điểm (các kèo sắp diễn ra nhất).</summary>
        private const int CandidateLimit = 300;
        private const int HistoryLimit = 50;

        private readonly IUnitOfWork _unitOfWork;

        public MatchmakingService(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        private sealed record Signal(DateTime At, int SportTypeId, int? CityId, int Hour, MatchSkillLevel? Skill);

        public async Task<MatchProfile> BuildProfileAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return MatchProfile.Empty;
            var since = VnTime.TodayDate.AddDays(-365);

            var fromBookings = await _unitOfWork.Bookings.Query().AsNoTracking()
                .Where(b => b.CustomerId == userId && !b.IsCounterBooking
                    && b.Status != BookingStatus.Cancelled && b.BookingDate >= since)
                .OrderByDescending(b => b.BookingDate).ThenByDescending(b => b.StartTime)
                .Take(HistoryLimit)
                .Select(b => new { b.BookingDate, b.StartTime, b.Court!.Facility!.SportTypeId, b.Court.Facility.CityId })
                .ToListAsync();

            var fromPosts = await _unitOfWork.MatchPosts.Query().AsNoTracking()
                .Where(p => p.Status != MatchPostStatus.Cancelled && p.MatchDate >= since
                    && (p.CreatorId == userId || p.JoinRequests.Any(r => r.UserId == userId && r.Status == JoinRequestStatus.Accepted)))
                .OrderByDescending(p => p.MatchDate).ThenByDescending(p => p.StartTime)
                .Take(HistoryLimit)
                .Select(p => new { p.MatchDate, p.StartTime, p.SportTypeId, CityId = p.Facility != null ? p.Facility.CityId : null, p.SkillLevel })
                .ToListAsync();

            var signals = fromBookings
                .Select(b => new Signal(BookingRules.At(b.BookingDate, b.StartTime), b.SportTypeId, b.CityId, b.StartTime.Hours, null))
                .Concat(fromPosts.Select(p => new Signal(BookingRules.At(p.MatchDate, p.StartTime), p.SportTypeId, p.CityId, p.StartTime.Hours,
                    p.SkillLevel == MatchSkillLevel.All ? null : p.SkillLevel)))
                .OrderByDescending(s => s.At)
                .ToList();
            if (signals.Count == 0) return MatchProfile.Empty;

            var sportId = MatchSuggester.Mode(signals.Select(s => s.SportTypeId));
            var cityId = MatchSuggester.Mode(signals.Where(s => s.CityId.HasValue).Select(s => s.CityId!.Value));
            var hour = MatchSuggester.Mode(signals.Select(s => s.Hour));
            var skill = MatchSuggester.Mode(signals.Where(s => s.Skill.HasValue).Select(s => s.Skill!.Value)) ?? MatchSkillLevel.All;

            var sportName = sportId == null ? null
                : await _unitOfWork.SportTypes.Query().Where(s => s.Id == sportId).Select(s => s.Name).FirstOrDefaultAsync();
            var cityName = cityId == null ? null
                : await _unitOfWork.Context.CityProvinces.Where(c => c.Id == cityId).Select(c => c.Name).FirstOrDefaultAsync();

            return new MatchProfile(sportId, sportName, cityId, cityName, hour, skill, signals.Count);
        }

        public async Task<(MatchProfile Profile, List<MatchSuggestion> Suggestions)> SuggestAsync(string userId, int take = MatchSuggester.DefaultTake)
        {
            var profile = await BuildProfileAsync(userId);

            // Kèo còn nhận người: đang mở, chưa tới giờ, không phải của mình, mình chưa gửi yêu cầu, còn chỗ / chưa chốt đối
            var candidates = await MatchPostQueries.NotStarted(_unitOfWork.MatchPosts.Query().AsNoTracking())
                .Include(p => p.SportType)
                .Include(p => p.Facility)
                .Include(p => p.Creator)
                .Include(p => p.JoinRequests)
                .Where(p => p.Status == MatchPostStatus.Open
                    && (p.Booking == null || p.Booking.Status != BookingStatus.Cancelled)
                    && p.CreatorId != userId
                    && !p.JoinRequests.Any(r => r.UserId == userId)
                    && (p.PostType == MatchPostType.FindOpponent
                        ? !p.JoinRequests.Any(r => r.Status == JoinRequestStatus.Accepted)
                        : p.CurrentSlots < p.TotalSlots))
                .OrderBy(p => p.MatchDate).ThenBy(p => p.StartTime)
                .Take(CandidateLimit)
                .ToListAsync();
            if (candidates.Count == 0) return (profile, new List<MatchSuggestion>());

            // Bỏ kèo trùng giờ với lịch đã chắc chắn của người dùng: kèo đã được nhận / tự tạo, hoặc sân đã đặt
            var from = candidates.Min(p => p.MatchDate);
            var to = candidates.Max(p => p.MatchDate);
            var busy = (await _unitOfWork.MatchPosts.Query().AsNoTracking()
                    .Where(p => p.MatchDate >= from && p.MatchDate <= to && p.Status != MatchPostStatus.Cancelled
                        && (p.Booking == null || p.Booking.Status != BookingStatus.Cancelled)
                        && (p.CreatorId == userId || p.JoinRequests.Any(r => r.UserId == userId && r.Status == JoinRequestStatus.Accepted)))
                    .Select(p => new { Date = p.MatchDate, Start = p.StartTime, End = p.EndTime })
                    .ToListAsync())
                .Concat(await _unitOfWork.Bookings.Query().AsNoTracking()
                    .Where(b => b.CustomerId == userId && !b.IsCounterBooking && b.BookingDate >= from && b.BookingDate <= to
                        && (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Pending))
                    .Select(b => new { Date = b.BookingDate, Start = b.StartTime, End = b.EndTime })
                    .ToListAsync())
                .ToList();

            var free = candidates.Where(p => !busy.Any(x => x.Date == p.MatchDate && x.Start < p.EndTime && x.End > p.StartTime));
            return (profile, MatchSuggester.Rank(free, profile, take));
        }
    }
}
