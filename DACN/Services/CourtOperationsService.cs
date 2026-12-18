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

    /// <summary>Kết quả khai báo sân dùng chung mặt sân, kèm các cặp đơn đã đặt trước đó đang trùng giờ nhau.</summary>
    public record SharedCourtsResult(bool Success, string Message, List<(Booking A, Booking B)> Conflicts)
    {
        public static SharedCourtsResult Fail(string message) => new(false, message, new List<(Booking, Booking)>());
    }

    /// <summary>
    /// Nghiệp vụ vận hành sân con của chủ sân: lịch bảo trì, sân dùng chung mặt sân và chuyển đơn sang sân con khác.
    /// </summary>
    public interface ICourtOperationsService
    {
        /// <summary>
        /// Chuyển 1 đơn còn hiệu lực sang sân con khác CÙNG cụm sân, giữ nguyên ngày giờ, tiền và mã vé.
        /// Sân đích phải đang hoạt động, không có đơn khác và không bảo trì trong khung giờ đó.
        /// </summary>
        Task<BookingResult> TransferBookingAsync(int bookingId, int targetCourtId, string? reason = null, string? actorId = null);

        /// <summary>
        /// Các sân con đang hoạt động mà đơn <paramref name="booking"/> chuyển sang được: cùng giờ không có đơn khác
        /// và không bảo trì, tính cả sân dùng chung mặt sân.
        /// </summary>
        Task<List<Court>> GetFreeCourtsAsync(int facilityId, Booking booking);

        /// <summary>
        /// Các đơn còn hiệu lực, chưa kết thúc của sân trùng khoảng thời gian [from, to).
        /// <paramref name="includeShared"/>: tính cả đơn ở sân dùng chung mặt sân (sân bảo trì thì các sân đó cũng không chơi được).
        /// </summary>
        Task<List<Booking>> GetAffectedBookingsAsync(int courtId, DateTime from, DateTime to, bool includeShared);

        /// <summary>
        /// Khai báo các sân dùng chung mặt sân với <paramref name="courtId"/> (thay toàn bộ khai báo cũ của sân này).
        /// Từ đó hai sân không nhận đơn trùng giờ; các đơn đã trùng từ trước được trả về để nhân viên xử lý.
        /// </summary>
        Task<SharedCourtsResult> SetSharedCourtsAsync(int courtId, IEnumerable<int> sharedCourtIds);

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

        public async Task<BookingResult> TransferBookingAsync(int bookingId, int targetCourtId, string? reason = null, string? actorId = null)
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
            if (BookingRules.EndsAt(booking) <= VnTime.Now)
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

            // Quy tắc giá khi chuyển sân: giữ nguyên số tiền khách đã trả / đã chốt. Chuyển sân là quyết định của chủ sân
            // (sân hỏng, bảo trì, xếp lại lịch) nên khách không phải trả thêm, cũng không phát sinh hoàn tiền chênh lệch.
            var matchPlayers = new List<(int PostId, string Title, string UserId)>();
            await using var transaction = await _unitOfWork.BeginTransactionAsync(IsolationLevel.Serializable);
            try
            {
                // Cùng khóa với lúc đặt sân: không để một khách đặt mới chen vào sân đích trong lúc đang chuyển
                await AppLock.AcquireAsync(_unitOfWork.Context, AppLock.BookingDay(target.FacilityId, booking.BookingDate));

                var overlap = await _unitOfWork.Bookings.FindOverlappingBookingAsync(target.Id, booking.BookingDate, booking.StartTime, booking.EndTime, excludeBookingId: booking.Id);
                if (overlap != null)
                {
                    return BookingResult.Failure(overlap.CourtId == target.Id
                        ? $"{target.Name} đã có đơn khác lúc {when}."
                        : $"Không chuyển sang {target.Name} được: {overlap.CourtName} dùng chung mặt sân đang có đơn #BK-{overlap.BookingId} lúc {when}.");
                }

                var maintenance = await _unitOfWork.Bookings.FindMaintenanceAsync(target.Id, booking.BookingDate, booking.StartTime, booking.EndTime);
                if (maintenance != null)
                {
                    return BookingResult.Failure($"{target.Name} có lịch bảo trì {BookingRules.MaintenanceText(maintenance)}.");
                }

                var note = $"Chuyển từ {oldCourt.Name} sang {target.Name} lúc {VnTime.Now:dd/MM HH:mm}"
                           + (string.IsNullOrWhiteSpace(reason) ? "" : $" · {reason.Trim()}");
                booking.Court = target;
                booking.CourtId = target.Id;
                booking.TransferNote = note.Length > 300 ? note[..300] : note;

                // Kèo ghép đội tạo từ đơn này: cập nhật tên sân, và báo cho người đã được nhận / đang chờ duyệt
                var posts = await _unitOfWork.Context.MatchPosts.Include(p => p.JoinRequests).Where(p => p.BookingId == booking.Id).ToListAsync();
                foreach (var p in posts)
                {
                    var venue = $"{target.Name} - {oldCourt.Facility?.Name}";
                    p.VenueName = venue.Length > 255 ? venue[..255] : venue;
                    if (p.Status is not (MatchPostStatus.Open or MatchPostStatus.Full)) continue;
                    matchPlayers.AddRange(p.JoinRequests.Where(r => r.Status != JoinRequestStatus.Rejected && r.UserId != booking.CustomerId)
                        .Select(r => (p.Id, p.Title, r.UserId)));
                }

                await BookingAudit.AddAsync(_unitOfWork.Context, booking.Id, actorId, BookingLogAction.CourtTransferred,
                    $"{oldCourt.Name} → {target.Name}" + (string.IsNullOrWhiteSpace(reason) ? "" : $" · {reason.Trim()}"));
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

            foreach (var player in matchPlayers)
            {
                await _notifications.NotifyUserAsync(player.UserId, $"Kèo \"{player.Title}\" đổi sang {target.Name}",
                    $"{oldCourt.Facility?.Name} · {when}: trận chuyển từ {oldCourt.Name} sang {target.Name}. Giờ chơi giữ nguyên.",
                    $"/Teamwork/Detail/{player.PostId}", "bi-arrow-left-right", "blue", sendEmail: true);
            }

            return BookingResult.Success(booking, $"Đã chuyển đơn #BK-{booking.Id} từ {oldCourt.Name} sang {target.Name} ({when}).");
        }

        public async Task<List<Court>> GetFreeCourtsAsync(int facilityId, Booking booking)
        {
            var date = booking.BookingDate;
            var courts = await _unitOfWork.Courts.Query().AsNoTracking()
                .Where(c => c.FacilityId == facilityId && c.IsActive && c.Id != booking.CourtId)
                .OrderBy(c => c.Name)
                .ToListAsync();
            if (courts.Count == 0) return courts;

            var shared = await SharedCourtMap.LoadAsync(_unitOfWork.Context, facilityId);
            var bookings = await _unitOfWork.Bookings.GetBookingsByFacilityAndDateAsync(facilityId, date);
            var maintenances = await _unitOfWork.Bookings.GetMaintenancesForDateAsync(shared.Expand(courts.Select(c => c.Id)), date);

            return courts
                .Where(c => !bookings.Any(b => b.Id != booking.Id && shared.SameGround(b.CourtId, c.Id)
                                               && b.StartTime < booking.EndTime && booking.StartTime < b.EndTime))
                .Where(c => BookingRules.FindMaintenance(maintenances.Where(m => shared.SameGround(m.CourtId, c.Id)), date, booking.StartTime, booking.EndTime) == null)
                .ToList();
        }

        // ============================ Sân dùng chung mặt sân ============================

        public async Task<SharedCourtsResult> SetSharedCourtsAsync(int courtId, IEnumerable<int> sharedCourtIds)
        {
            var db = _unitOfWork.Context;
            var court = await _unitOfWork.Courts.Query().AsNoTracking().FirstOrDefaultAsync(c => c.Id == courtId);
            if (court == null) return SharedCourtsResult.Fail("Sân con không tồn tại.");

            var ids = sharedCourtIds.Where(id => id != courtId).Distinct().ToList();
            var others = await _unitOfWork.Courts.Query().AsNoTracking()
                .Where(c => ids.Contains(c.Id) && c.FacilityId == court.FacilityId)
                .OrderBy(c => c.Name)
                .ToListAsync();
            if (others.Count != ids.Count) return SharedCourtsResult.Fail("Chỉ ghép được các sân con trong cùng một cụm sân.");

            await using (var transaction = await _unitOfWork.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                try
                {
                    await AppLock.AcquireAsync(db, $"court-links:{court.FacilityId}");
                    var current = await db.CourtLinks.Where(l => l.CourtId == courtId || l.LinkedCourtId == courtId).ToListAsync();
                    var currentIds = current.Select(l => l.CourtId == courtId ? l.LinkedCourtId : l.CourtId).ToHashSet();
                    db.CourtLinks.RemoveRange(current.Where(l => !ids.Contains(l.CourtId == courtId ? l.LinkedCourtId : l.CourtId)));
                    db.CourtLinks.AddRange(ids.Where(id => !currentIds.Contains(id)).Select(id => CourtLink.Between(courtId, id)));
                    await _unitOfWork.CompleteAsync();
                    await transaction.CommitAsync();
                }
                catch (Exception ex) when (IsConcurrencyConflict(ex))
                {
                    db.ChangeTracker.Clear();
                    _logger.LogWarning(ex, "Xung đột khi lưu sân dùng chung mặt sân của sân {CourtId}", courtId);
                    return SharedCourtsResult.Fail("Sân đang có đơn được đặt cùng lúc. Vui lòng thử lại.");
                }
            }

            var conflicts = new List<(Booking A, Booking B)>();
            if (ids.Count > 0)
            {
                var bookings = await GetAffectedBookingsAsync(courtId, VnTime.Now, VnTime.Now.AddYears(1), includeShared: true);
                foreach (var a in bookings.Where(b => b.CourtId == courtId))
                    conflicts.AddRange(bookings
                        .Where(b => b.CourtId != courtId && b.BookingDate == a.BookingDate && b.StartTime < a.EndTime && a.StartTime < b.EndTime)
                        .Select(b => (a, b)));
            }

            return new SharedCourtsResult(true, ids.Count == 0
                ? $"{court.Name} không còn dùng chung mặt sân với sân nào, nhận đặt độc lập."
                : $"{court.Name} dùng chung mặt sân với {string.Join(", ", others.Select(o => o.Name))}: các sân này không nhận đơn trùng giờ với nhau.", conflicts);
        }

        // ============================ Bảo trì ============================

        public async Task<List<Booking>> GetAffectedBookingsAsync(int courtId, DateTime from, DateTime to, bool includeShared)
        {
            var courtIds = new List<int> { courtId };
            if (includeShared)
            {
                courtIds.AddRange(await _unitOfWork.Context.CourtLinks.AsNoTracking()
                    .Where(l => l.CourtId == courtId || l.LinkedCourtId == courtId)
                    .Select(l => l.CourtId == courtId ? l.LinkedCourtId : l.CourtId)
                    .ToListAsync());
            }

            var fromDate = DateOnly.FromDateTime(from);
            var toDate = DateOnly.FromDateTime(to);
            var threshold = BookingRules.HoldThreshold(DateTime.UtcNow);

            var candidates = await _unitOfWork.Bookings.Query().AsNoTracking()
                .Include(b => b.Court)
                .Where(BookingRules.IsActive(threshold))
                .Where(b => courtIds.Contains(b.CourtId) && b.Status != BookingStatus.Completed
                            && b.BookingDate >= fromDate && b.BookingDate <= toDate)
                .OrderBy(b => b.BookingDate).ThenBy(b => b.StartTime)
                .ToListAsync();

            var now = VnTime.Now;
            return candidates
                .Where(b => BookingRules.At(b.BookingDate, b.StartTime) < to && BookingRules.At(b.BookingDate, b.EndTime) > from)
                .Where(b => BookingRules.EndsAt(b) > now)
                .ToList();
        }

        public async Task<MaintenanceResult> AddMaintenanceAsync(int courtId, DateTime startAt, DateTime endAt, string? reason, bool autoTransfer, string? userId)
        {
            if (endAt <= startAt)
                return MaintenanceResult.Fail("Thời gian kết thúc bảo trì phải sau thời gian bắt đầu.");
            if (endAt <= VnTime.Now)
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

            // Các đơn đang đặt sân này (hoặc sân dùng chung mặt sân) trong lúc bảo trì
            var affected = await GetAffectedBookingsAsync(courtId, startAt, endAt, includeShared: true);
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

                var free = await GetFreeCourtsAsync(court.FacilityId, b);
                BookingResult? result = null;
                foreach (var target in free)
                {
                    result = await TransferBookingAsync(b.Id, target.Id, $"{court.Name} bảo trì" + (cleanReason == null ? "" : $": {cleanReason}"), userId);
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
                if (e is SqlException sql && sql.Number is 1205 or 50001) return true; // deadlock hoặc hết giờ chờ khóa AppLock
            }
            return false;
        }
    }
}
