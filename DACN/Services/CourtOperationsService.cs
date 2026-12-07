using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.DTOs;
using DACN.Models.Enums;
using DACN.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DACN.Services
{
    /// <summary>Kết quả tạo lịch bảo trì: số đơn đã được chuyển sang sân khác và các đơn còn trùng lịch bảo trì.</summary>
    public record MaintenanceResult(bool Success, string Message, int MovedCount, List<Booking> Unresolved)
    {
        public static MaintenanceResult Fail(string message) => new(false, message, 0, new List<Booking>());
    }

    /// <summary>
    /// Nghiệp vụ vận hành sân con của chủ sân: lịch bảo trì và chuyển đơn sang sân con khác.
    /// </summary>
    public interface ICourtOperationsService
    {
        /// <summary>
        /// Chuyển 1 đơn còn hiệu lực sang sân con khác CÙNG cụm sân, giữ nguyên ngày giờ, tiền và mã vé.
        /// Sân đích phải đang hoạt động, không có đơn khác và không bảo trì trong khung giờ đó.
        /// </summary>
        Task<BookingResult> TransferBookingAsync(int bookingId, int targetCourtId, string? reason = null);

        /// <summary>Các sân con đang hoạt động của cụm còn trống (không có đơn, không bảo trì) trong khoảng giờ.</summary>
        Task<List<Court>> GetFreeCourtsAsync(int facilityId, DateOnly date, TimeSpan start, TimeSpan end, int? excludeCourtId = null);

        /// <summary>Các đơn còn hiệu lực, chưa kết thúc của sân trùng khoảng thời gian [from, to).</summary>
        Task<List<Booking>> GetAffectedBookingsAsync(int courtId, DateTime from, DateTime to);

        /// <summary>
        /// Tạo lịch bảo trì cho sân con. Nếu <paramref name="autoTransfer"/> = true, các đơn bị trùng được tự động
        /// chuyển sang sân con khác còn trống; đơn không tìm được sân trống được trả về để chủ sân xử lý.
        /// </summary>
        Task<MaintenanceResult> AddMaintenanceAsync(int courtId, DateTime startAt, DateTime endAt, string? reason, bool autoTransfer, string? userId);

        /// <summary>Kết thúc sớm / xóa lịch bảo trì.</summary>
        Task<bool> DeleteMaintenanceAsync(int maintenanceId);
    }

    public class CourtOperationsService : ICourtOperationsService
    {
        /// <summary>Một lịch bảo trì dài tối đa ngần này ngày.</summary>
        public const int MaxMaintenanceDays = 90;

        private readonly IUnitOfWork _unitOfWork;
        private readonly INotificationService _notifications;
        private readonly ILogger<CourtOperationsService> _logger;

        public CourtOperationsService(IUnitOfWork unitOfWork, INotificationService notifications, ILogger<CourtOperationsService> logger)
        {
            _unitOfWork = unitOfWork;
            _notifications = notifications;
            _logger = logger;
        }

        // ============================ Chuyển sân ============================

        public async Task<BookingResult> TransferBookingAsync(int bookingId, int targetCourtId, string? reason = null)
        {
            var booking = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || booking.Court == null)
            {
                return BookingResult.Failure("Đơn đặt sân không tồn tại.");
            }

            if (booking.Status == BookingStatus.Cancelled)
                return BookingResult.Failure($"Đơn #BK-{bookingId} đã bị hủy nên không thể chuyển sân.");
            if (booking.Status == BookingStatus.Completed)
                return BookingResult.Failure($"Đơn #BK-{bookingId} đã hoàn thành nên không thể chuyển sân.");
            if (BookingRules.EndsAt(booking) <= DateTime.Now)
                return BookingResult.Failure($"Đơn #BK-{bookingId} đã qua giờ chơi nên không thể chuyển sân.");
            if (!BookingRules.IsActiveNow(booking, DateTime.UtcNow))
                return BookingResult.Failure($"Đơn #BK-{bookingId} đã hết hạn giữ chỗ nên không thể chuyển sân.");
            if (booking.CourtId == targetCourtId)
                return BookingResult.Failure($"Đơn #BK-{bookingId} đang ở {booking.Court.Name} rồi.");

            var target = await _unitOfWork.Courts.Query().FirstOrDefaultAsync(c => c.Id == targetCourtId);
            if (target == null || target.FacilityId != booking.Court.FacilityId)
                return BookingResult.Failure("Chỉ chuyển được sang sân con khác trong cùng cụm sân.");
            if (!target.IsActive)
                return BookingResult.Failure($"{target.Name} đang tạm ngưng hoạt động.");

            var oldCourt = booking.Court;
            var when = $"{booking.BookingDate:dd/MM/yyyy} {BookingRules.Hm(booking.StartTime)}–{BookingRules.Hm(booking.EndTime)}";

            await using var transaction = await _unitOfWork.BeginTransactionAsync(IsolationLevel.Serializable);
            try
            {
                if (await _unitOfWork.Bookings.HasOverlappingBookingAsync(target.Id, booking.BookingDate, booking.StartTime, booking.EndTime, excludeBookingId: booking.Id))
                {
                    return BookingResult.Failure($"{target.Name} đã có đơn khác lúc {when}.");
                }

                var maintenance = await _unitOfWork.Bookings.FindMaintenanceAsync(target.Id, booking.BookingDate, booking.StartTime, booking.EndTime);
                if (maintenance != null)
                {
                    return BookingResult.Failure($"{target.Name} có lịch bảo trì {BookingRules.MaintenanceText(maintenance)}.");
                }

                var note = $"Chuyển từ {oldCourt.Name} sang {target.Name} lúc {DateTime.Now:dd/MM HH:mm}"
                           + (string.IsNullOrWhiteSpace(reason) ? "" : $" · {reason.Trim()}");
                booking.Court = target;
                booking.CourtId = target.Id;
                booking.TransferNote = note.Length > 300 ? note[..300] : note;

                // Kèo ghép đội tạo từ đơn này: cập nhật tên sân cho người chơi khác
                var posts = await _unitOfWork.Context.MatchPosts.Where(p => p.BookingId == booking.Id).ToListAsync();
                foreach (var p in posts)
                {
                    p.VenueName = $"{target.Name} - {oldCourt.Facility?.Name}";
                }

                await _unitOfWork.CompleteAsync();
                await transaction.CommitAsync();
            }
            catch (Exception ex) when (IsConcurrencyConflict(ex))
            {
                _unitOfWork.Context.ChangeTracker.Clear();
                _logger.LogWarning(ex, "Xung đột khi chuyển đơn {BookingId} sang sân {CourtId}", bookingId, targetCourtId);
                return BookingResult.Failure("Đơn hoặc sân vừa được cập nhật ở nơi khác. Vui lòng tải lại trang và thử lại.");
            }

            _logger.LogInformation("Chuyển đơn {BookingId}: sân {From} → {To}", bookingId, oldCourt.Id, target.Id);

            if (!booking.IsCounterBooking)
            {
                try
                {
                    await _notifications.NotifyUserAsync(booking.CustomerId,
                        $"Đơn #BK-{booking.Id} được chuyển sang {target.Name}",
                        $"{oldCourt.Facility?.Name} · {when}: chủ sân đã chuyển bạn từ {oldCourt.Name} sang {target.Name}"
                        + (string.IsNullOrWhiteSpace(reason) ? "" : $" ({reason.Trim()})")
                        + ". Giờ chơi, số tiền và mã vé giữ nguyên.",
                        $"/Booking/Confirmation?bookingId={booking.Id}", "bi-arrow-left-right", "blue", sendEmail: true);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Không gửi được thông báo chuyển sân cho đơn {BookingId}", bookingId);
                }
            }

            return BookingResult.Success(booking, $"Đã chuyển đơn #BK-{booking.Id} từ {oldCourt.Name} sang {target.Name} ({when}).");
        }

        public async Task<List<Court>> GetFreeCourtsAsync(int facilityId, DateOnly date, TimeSpan start, TimeSpan end, int? excludeCourtId = null)
        {
            var courts = await _unitOfWork.Courts.Query().AsNoTracking()
                .Where(c => c.FacilityId == facilityId && c.IsActive && (!excludeCourtId.HasValue || c.Id != excludeCourtId.Value))
                .OrderBy(c => c.Name)
                .ToListAsync();
            if (courts.Count == 0) return courts;

            var bookings = await _unitOfWork.Bookings.GetBookingsByFacilityAndDateAsync(facilityId, date);
            var maintenances = await _unitOfWork.Bookings.GetMaintenancesForDateAsync(courts.Select(c => c.Id), date);

            return courts
                .Where(c => !bookings.Any(b => b.CourtId == c.Id && b.StartTime < end && start < b.EndTime))
                .Where(c => BookingRules.FindMaintenance(maintenances.Where(m => m.CourtId == c.Id), date, start, end) == null)
                .ToList();
        }

        // ============================ Bảo trì ============================

        public async Task<List<Booking>> GetAffectedBookingsAsync(int courtId, DateTime from, DateTime to)
        {
            var fromDate = DateOnly.FromDateTime(from);
            var toDate = DateOnly.FromDateTime(to);
            var threshold = BookingRules.HoldThreshold(DateTime.UtcNow);

            var candidates = await _unitOfWork.Bookings.Query().AsNoTracking()
                .Include(b => b.Court)
                .Where(BookingRules.IsActive(threshold))
                .Where(b => b.CourtId == courtId && b.Status != BookingStatus.Completed
                            && b.BookingDate >= fromDate && b.BookingDate <= toDate)
                .OrderBy(b => b.BookingDate).ThenBy(b => b.StartTime)
                .ToListAsync();

            var now = DateTime.Now;
            return candidates
                .Where(b => BookingRules.At(b.BookingDate, b.StartTime) < to && BookingRules.At(b.BookingDate, b.EndTime) > from)
                .Where(b => BookingRules.EndsAt(b) > now)
                .ToList();
        }

        public async Task<MaintenanceResult> AddMaintenanceAsync(int courtId, DateTime startAt, DateTime endAt, string? reason, bool autoTransfer, string? userId)
        {
            if (endAt <= startAt)
                return MaintenanceResult.Fail("Thời gian kết thúc bảo trì phải sau thời gian bắt đầu.");
            if (endAt <= DateTime.Now)
                return MaintenanceResult.Fail("Thời gian kết thúc bảo trì đã qua.");
            if ((endAt - startAt).TotalDays > MaxMaintenanceDays)
                return MaintenanceResult.Fail($"Một lịch bảo trì dài tối đa {MaxMaintenanceDays} ngày. Nếu sân ngưng lâu hơn, hãy dùng nút Tạm ngưng sân.");

            var court = await _unitOfWork.Courts.Query().FirstOrDefaultAsync(c => c.Id == courtId);
            if (court == null) return MaintenanceResult.Fail("Sân con không tồn tại.");

            var duplicated = await _unitOfWork.Context.CourtMaintenances
                .AnyAsync(m => m.CourtId == courtId && m.StartAt < endAt && m.EndAt > startAt);
            if (duplicated)
                return MaintenanceResult.Fail($"{court.Name} đã có lịch bảo trì trùng khoảng thời gian này. Hãy xóa lịch cũ hoặc chọn thời gian khác.");

            var cleanReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            if (cleanReason?.Length > 300) cleanReason = cleanReason[..300];

            var maintenance = new CourtMaintenance
            {
                CourtId = courtId,
                StartAt = startAt,
                EndAt = endAt,
                Reason = cleanReason,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = userId
            };
            _unitOfWork.Context.CourtMaintenances.Add(maintenance);
            await _unitOfWork.CompleteAsync();

            // Các đơn đang đặt sân này trong lúc bảo trì
            var affected = await GetAffectedBookingsAsync(courtId, startAt, endAt);
            int moved = 0;
            var unresolved = new List<Booking>();
            var movedLines = new List<string>();

            foreach (var b in affected)
            {
                if (!autoTransfer)
                {
                    unresolved.Add(b);
                    continue;
                }

                var free = await GetFreeCourtsAsync(court.FacilityId, b.BookingDate, b.StartTime, b.EndTime, excludeCourtId: courtId);
                BookingResult? result = null;
                foreach (var target in free)
                {
                    result = await TransferBookingAsync(b.Id, target.Id, $"{court.Name} bảo trì" + (cleanReason == null ? "" : $": {cleanReason}"));
                    if (result.IsSuccess)
                    {
                        moved++;
                        movedLines.Add($"#BK-{b.Id} → {target.Name}");
                        break;
                    }
                }
                if (result?.IsSuccess != true) unresolved.Add(b);
            }

            var msg = $"Đã tạo lịch bảo trì {court.Name}: {BookingRules.MaintenanceText(maintenance)}.";
            if (moved > 0) msg += $" Đã tự động chuyển {moved} đơn sang sân trống ({string.Join(", ", movedLines)}).";
            if (unresolved.Count > 0)
                msg += $" Còn {unresolved.Count} đơn trùng giờ bảo trì ({string.Join(", ", unresolved.Select(u => $"#BK-{u.Id}"))}) — hãy chuyển sân hoặc hủy các đơn này ở Bảng lịch.";

            return new MaintenanceResult(true, msg, moved, unresolved);
        }

        public async Task<bool> DeleteMaintenanceAsync(int maintenanceId)
        {
            var m = await _unitOfWork.Context.CourtMaintenances.FirstOrDefaultAsync(x => x.Id == maintenanceId);
            if (m == null) return false;
            _unitOfWork.Context.CourtMaintenances.Remove(m);
            await _unitOfWork.CompleteAsync();
            return true;
        }

        private static bool IsConcurrencyConflict(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is DbUpdateConcurrencyException) return true;
                if (e is SqlException sql && sql.Number == 1205) return true;
            }
            return false;
        }
    }
}
