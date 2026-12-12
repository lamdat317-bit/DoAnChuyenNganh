using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Services;

namespace DACN.Repositories
{
    public interface IBookingRepository : IRepository<Booking>
    {
        /// <summary>
        /// Đơn còn hiệu lực đầu tiên chiếm khoảng [newStart, newEnd) của sân, tính cả đơn ở các sân dùng chung mặt sân
        /// (null nếu còn trống).
        /// </summary>
        Task<SlotConflict?> FindOverlappingBookingAsync(int courtId, DateOnly bookingDate, TimeSpan newStart, TimeSpan newEnd, int? excludeBookingId = null);
        Task<List<Booking>> GetBookingsByCourtAndDateAsync(int courtId, DateOnly bookingDate);
        Task<List<Booking>> GetBookingsByFacilityAndDateAsync(int facilityId, DateOnly bookingDate);
        Task<List<Booking>> GetCustomerBookingsAsync(string customerId);
        Task<Booking?> GetBookingDetailAsync(int bookingId);

        /// <summary>Lịch bảo trì của các sân con có giao với ngày <paramref name="date"/>.</summary>
        Task<List<CourtMaintenance>> GetMaintenancesForDateAsync(IEnumerable<int> courtIds, DateOnly date);

        /// <summary>
        /// Lịch bảo trì đầu tiên trùng khoảng [start, end) của ngày đặt, của chính sân đó hoặc sân dùng chung mặt sân
        /// (null nếu không trùng).
        /// </summary>
        Task<CourtMaintenance?> FindMaintenanceAsync(int courtId, DateOnly bookingDate, TimeSpan start, TimeSpan end);
    }
}
