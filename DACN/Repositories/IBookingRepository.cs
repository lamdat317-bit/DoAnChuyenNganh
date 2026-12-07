using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DACN.Models;

namespace DACN.Repositories
{
    public interface IBookingRepository : IRepository<Booking>
    {
        Task<bool> HasOverlappingBookingAsync(int courtId, DateOnly bookingDate, TimeSpan newStart, TimeSpan newEnd, int? excludeBookingId = null);
        Task<List<Booking>> GetBookingsByCourtAndDateAsync(int courtId, DateOnly bookingDate);
        Task<List<Booking>> GetBookingsByFacilityAndDateAsync(int facilityId, DateOnly bookingDate);
        Task<List<Booking>> GetCustomerBookingsAsync(string customerId);
        Task<Booking?> GetBookingDetailAsync(int bookingId);

        /// <summary>Lịch bảo trì của các sân con có giao với ngày <paramref name="date"/>.</summary>
        Task<List<CourtMaintenance>> GetMaintenancesForDateAsync(IEnumerable<int> courtIds, DateOnly date);

        /// <summary>Lịch bảo trì đầu tiên của sân trùng khoảng [start, end) của ngày đặt (null nếu không trùng).</summary>
        Task<CourtMaintenance?> FindMaintenanceAsync(int courtId, DateOnly bookingDate, TimeSpan start, TimeSpan end);
    }
}
