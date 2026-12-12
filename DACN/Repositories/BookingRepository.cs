using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;
using Microsoft.EntityFrameworkCore;

namespace DACN.Repositories
{
    public class BookingRepository : Repository<Booking>, IBookingRepository
    {
        public BookingRepository(ApplicationDbContext context) : base(context)
        {
        }

        /// <summary>Sân này và các sân dùng chung mặt sân với nó (xem <see cref="SharedCourtMap"/>).</summary>
        private async Task<List<int>> GroundCourtIdsAsync(int courtId)
        {
            var shared = await _context.CourtLinks.AsNoTracking()
                .Where(l => l.CourtId == courtId || l.LinkedCourtId == courtId)
                .Select(l => l.CourtId == courtId ? l.LinkedCourtId : l.CourtId)
                .ToListAsync();
            shared.Insert(0, courtId);
            return shared;
        }

        /// <summary>
        /// Kiểm tra trùng lịch với các đơn CÒN HIỆU LỰC (xem <see cref="BookingRules.IsActive"/>):
        /// đơn đã hủy hoặc đơn giữ chỗ đã quá hạn chưa thanh toán không chặn khung giờ.
        /// </summary>
        public async Task<SlotConflict?> FindOverlappingBookingAsync(int courtId, DateOnly bookingDate, TimeSpan newStart, TimeSpan newEnd, int? excludeBookingId = null)
        {
            var holdThreshold = BookingRules.SlotReleaseThreshold(DateTime.UtcNow);

            // Hỏi từng sân một để truy vấn luôn đi theo chỉ mục IX_Bookings_OverlapCheck:
            // transaction Serializable chỉ khóa đúng khoảng giờ của các sân này, không khóa lây sang sân khác
            foreach (var id in await GroundCourtIdsAsync(courtId))
            {
                var query = _dbSet.AsNoTracking()
                    .Where(BookingRules.IsActive(holdThreshold))
                    .Where(b => b.CourtId == id
                             && b.BookingDate == bookingDate
                             && newStart < b.EndTime
                             && newEnd > b.StartTime);

                if (excludeBookingId.HasValue)
                {
                    query = query.Where(b => b.Id != excludeBookingId.Value);
                }

                var conflict = await query.OrderBy(b => b.StartTime)
                    .Select(b => new SlotConflict(b.Id, b.CourtId, b.Court!.Name))
                    .FirstOrDefaultAsync();
                if (conflict != null) return conflict;
            }
            return null;
        }

        /// <summary>Các đơn còn hiệu lực của 1 sân trong ngày (bỏ qua đơn hủy / giữ chỗ quá hạn).</summary>
        public async Task<List<Booking>> GetBookingsByCourtAndDateAsync(int courtId, DateOnly bookingDate)
        {
            var holdThreshold = BookingRules.SlotReleaseThreshold(DateTime.UtcNow);

            return await _dbSet.AsNoTracking()
                .Include(b => b.Customer)
                .Where(BookingRules.IsActive(holdThreshold))
                .Where(b => b.CourtId == courtId
                         && b.BookingDate == bookingDate)
                .OrderBy(b => b.StartTime)
                .ToListAsync();
        }

        /// <summary>Các đơn còn hiệu lực của cả cụm sân trong ngày (bỏ qua đơn hủy / giữ chỗ quá hạn).</summary>
        public async Task<List<Booking>> GetBookingsByFacilityAndDateAsync(int facilityId, DateOnly bookingDate)
        {
            var holdThreshold = BookingRules.SlotReleaseThreshold(DateTime.UtcNow);

            return await _dbSet.AsNoTracking()
                .Include(b => b.Court)
                .Include(b => b.Customer)
                .Where(BookingRules.IsActive(holdThreshold))
                .Where(b => b.Court != null
                         && b.Court.FacilityId == facilityId
                         && b.BookingDate == bookingDate)
                .OrderBy(b => b.StartTime)
                .ToListAsync();
        }

        public async Task<List<Booking>> GetCustomerBookingsAsync(string customerId)
        {
            return await _dbSet.AsNoTracking()
                .Include(b => b.Court)
                    .ThenInclude(c => c!.Facility)
                        .ThenInclude(f => f!.SportType)
                .Include(b => b.ServiceDetails)
                    .ThenInclude(sd => sd.FacilityService)
                .Where(b => b.CustomerId == customerId && !b.IsCounterBooking)
                .OrderByDescending(b => b.BookingDate)
                .ThenByDescending(b => b.StartTime)
                .ToListAsync();
        }

        public async Task<List<CourtMaintenance>> GetMaintenancesForDateAsync(IEnumerable<int> courtIds, DateOnly date)
        {
            var ids = courtIds.Distinct().ToList();
            var dayStart = date.ToDateTime(TimeOnly.MinValue);
            var dayEnd = dayStart.AddDays(1);
            return await _context.CourtMaintenances.AsNoTracking()
                .Where(m => ids.Contains(m.CourtId) && m.StartAt < dayEnd && m.EndAt > dayStart)
                .OrderBy(m => m.StartAt)
                .ToListAsync();
        }

        public async Task<CourtMaintenance?> FindMaintenanceAsync(int courtId, DateOnly bookingDate, TimeSpan start, TimeSpan end)
        {
            var from = BookingRules.At(bookingDate, start);
            var to = BookingRules.At(bookingDate, end);
            foreach (var id in await GroundCourtIdsAsync(courtId))
            {
                var maintenance = await _context.CourtMaintenances.AsNoTracking()
                    .Where(m => m.CourtId == id && m.StartAt < to && m.EndAt > from)
                    .OrderBy(m => m.StartAt)
                    .FirstOrDefaultAsync();
                if (maintenance != null) return maintenance;
            }
            return null;
        }

        public async Task<Booking?> GetBookingDetailAsync(int bookingId)
        {
            return await _dbSet
                .Include(b => b.Court)
                    .ThenInclude(c => c!.Facility)
                        .ThenInclude(f => f!.SportType)
                .Include(b => b.Customer)
                .Include(b => b.ServiceDetails)
                    .ThenInclude(sd => sd.FacilityService)
                .FirstOrDefaultAsync(b => b.Id == bookingId);
        }
    }
}
