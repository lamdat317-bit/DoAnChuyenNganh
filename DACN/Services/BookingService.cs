using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.DTOs;
using DACN.Models.Enums;
using DACN.Models.ViewModels;
using DACN.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace DACN.Services
{
    public class BookingService : IBookingService
    {
        private static readonly string ExpiredHoldNote =
            $"[Tự động hủy: quá {BookingRules.HoldMinutes} phút giữ chỗ chưa thanh toán]";

        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<BookingService> _logger;
        private readonly INotificationService _notifications;

        /// <summary>Khách chỉ được đặt trước tối đa ngần này ngày.</summary>
        public const int MaxAdvanceDays = 60;

        /// <summary>Thời lượng tối đa của 1 đơn khách đặt online (giờ).</summary>
        public const int MaxHoursPerBooking = 6;

        /// <summary>
        /// Số lượt giữ chỗ chưa thanh toán tối đa 1 tài khoản được có cùng lúc (chống giữ hết khung giờ).
        /// Các đơn đặt nhiều sân trong cùng 1 lần (cùng mã nhóm) chỉ tính là 1 lượt.
        /// </summary>
        public const int MaxActiveHoldsPerCustomer = 2;

        /// <summary>Số sân con / khung giờ tối đa trong 1 lần đặt.</summary>
        public const int MaxCourtsPerOrder = 8;

        public BookingService(IUnitOfWork unitOfWork, ILogger<BookingService> logger, INotificationService notifications)
        {
            _unitOfWork = unitOfWork;
            _logger = logger;
            _notifications = notifications;
        }

        /// <summary>
        /// Khách đặt sân online: đơn ở trạng thái Pending, giữ chỗ trong <see cref="BookingRules.HoldMinutes"/> phút chờ thanh toán.
        /// </summary>
        public Task<BookingResult> CreateBookingAsync(BookingDto dto)
            => CreateBookingsCoreAsync(new List<BookingDto> { dto }, isCounterBooking: false, totalAmountOverride: null, isPaid: false, actorId: null, priceReason: null);

        /// <summary>
        /// Khách đặt NHIỀU sân con (cùng 1 cụm sân) trong 1 lần: tất cả đơn được tạo trong cùng 1 transaction
        /// (thiếu 1 sân là không tạo đơn nào), dùng chung mã nhóm để giữ chỗ và thanh toán 1 lần.
        /// </summary>
        public Task<BookingResult> CreateGroupBookingAsync(List<BookingDto> items)
            => CreateBookingsCoreAsync(items, isCounterBooking: false, totalAmountOverride: null, isPaid: false, actorId: null, priceReason: null);

        /// <summary>
        /// Chủ sân đặt nhanh tại quầy: đơn được xác nhận ngay (Confirmed), có thể đã hoặc chưa thu tiền.
        /// </summary>
        public Task<BookingResult> CreateCounterBookingAsync(BookingDto dto, decimal? totalAmountOverride, bool isPaid, string? actorId = null, string? priceReason = null)
            => CreateBookingsCoreAsync(new List<BookingDto> { dto }, isCounterBooking: true, totalAmountOverride, isPaid, actorId, priceReason);

        /// <summary>Chủ sân đặt tại quầy nhiều sân con cùng lúc (giá riêng, nếu nhập, áp dụng cho MỖI sân).</summary>
        public Task<BookingResult> CreateCounterGroupBookingAsync(List<BookingDto> items, decimal? pricePerCourtOverride, bool isPaid, string? actorId = null, string? priceReason = null)
            => CreateBookingsCoreAsync(items, isCounterBooking: true, pricePerCourtOverride, isPaid, actorId, priceReason);

        /// <summary>
        /// Tạo 1 hoặc nhiều đơn đặt sân với cơ chế bảo vệ Race Condition & Double Booking bằng Serializable Transaction.
        /// Mọi sân con phải thuộc cùng 1 cụm sân. Dịch vụ đính kèm được ghi vào đơn đầu tiên
        /// (đơn đầu tiên bị hủy thì dịch vụ chuyển sang đơn còn lại của nhóm, xem PaymentService.MoveGroupServicesAsync).
        /// </summary>
        private async Task<BookingResult> CreateBookingsCoreAsync(List<BookingDto> items, bool isCounterBooking, decimal? totalAmountOverride, bool isPaid, string? actorId, string? priceReason)
        {
            priceReason = string.IsNullOrWhiteSpace(priceReason) ? null : priceReason.Trim();
            if (priceReason?.Length > 200) return BookingResult.Failure("Lý do giá riêng tối đa 200 ký tự.");

            if (items == null || items.Count == 0)
            {
                return BookingResult.Failure("Vui lòng chọn ít nhất một sân và khung giờ.");
            }
            if (items.Count > MaxCourtsPerOrder)
            {
                return BookingResult.Failure($"Mỗi lần đặt tối đa {MaxCourtsPerOrder} sân / khung giờ.");
            }

            var first = items[0];

            // 1. Validation thời gian cơ bản
            var today = DateOnly.FromDateTime(VnTime.Now);
            var nowTime = VnTime.Now.TimeOfDay;

            foreach (var dto in items)
            {
                var contactError = BookingRules.ContactError(dto.CustomerName, dto.CustomerPhone, dto.Note);
                if (contactError != null) return BookingResult.Failure(contactError);

                if (dto.StartTime >= dto.EndTime)
                {
                    return BookingResult.Failure("Giờ bắt đầu phải nhỏ hơn giờ kết thúc.");
                }

                if (dto.BookingDate < today)
                {
                    return BookingResult.Failure("Không thể đặt sân cho ngày trong quá khứ.");
                }

                // Chỉ từ chối nếu toàn bộ khung giờ đã kết thúc trong ngày hôm nay
                if (dto.BookingDate == today && dto.EndTime <= nowTime)
                {
                    return BookingResult.Failure("Khung giờ này đã kết thúc trong ngày hôm nay. Vui lòng chọn khung giờ tiếp theo.");
                }
            }

            // 2. Kiểm tra các sân có tồn tại, đang hoạt động và cùng 1 cụm sân
            var courtIds = items.Select(i => i.CourtId).Distinct().ToList();
            var courtById = await _unitOfWork.Courts.Query()
                .Include(c => c.Facility)
                .Include(c => c.TimeSlots)
                .Where(c => courtIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id);

            foreach (var id in courtIds)
            {
                if (!courtById.TryGetValue(id, out var c) || !c.IsActive)
                {
                    return BookingResult.Failure(c == null
                        ? "Sân không tồn tại hoặc hiện đang tạm ngưng hoạt động."
                        : $"{c.Name} hiện đang tạm ngưng hoạt động.");
                }
            }

            var court = courtById[first.CourtId];
            if (courtById.Values.Any(c => c.FacilityId != court.FacilityId))
            {
                return BookingResult.Failure("Chỉ đặt được nhiều sân con trong cùng một cụm sân.");
            }

            // Khách chỉ đặt được cụm sân đang hiển thị công khai (Approved)
            if (!isCounterBooking && court.Facility?.ApprovalStatus != FacilityApprovalStatus.Approved)
            {
                return BookingResult.Failure("Cụm sân này chưa được duyệt nên chưa nhận đặt sân online.");
            }

            // Tiền đặt online chuyển thẳng vào ví Chủ sân: Chủ sân tự đặt thì không thanh toán cho chính mình được
            if (!isCounterBooking && court.Facility?.OwnerId == first.CustomerId)
            {
                return BookingResult.Failure("Bạn là chủ cụm sân này nên không cần đặt online. Hãy dùng Đặt tại quầy trong Bảng lịch.");
            }

            // Email chưa xác nhận thì chưa giữ chỗ được: nếu không, một người lập nhiều tài khoản bằng email bịa là khóa được cả sân
            if (!isCounterBooking && !await _unitOfWork.Context.Users.AnyAsync(u => u.Id == first.CustomerId && u.EmailConfirmed))
            {
                return BookingResult.Failure("Bạn cần xác nhận email trước khi đặt sân. Vào Hồ sơ cá nhân để gửi lại email xác nhận.");
            }

            foreach (var dto in items)
            {
                var c = courtById[dto.CourtId];
                if (!isCounterBooking && (dto.EndTime - dto.StartTime).TotalHours > MaxHoursPerBooking)
                {
                    return BookingResult.Failure($"Mỗi sân đặt tối đa {MaxHoursPerBooking} tiếng liên tiếp ({c.Name}).");
                }

                if (!isCounterBooking && dto.BookingDate > today.AddDays(MaxAdvanceDays))
                {
                    return BookingResult.Failure($"Chỉ nhận đặt trước tối đa {MaxAdvanceDays} ngày.");
                }

                // Kiểm tra khung giờ nằm trong giờ hoạt động (hỗ trợ sân mở qua nửa đêm; một đơn không vắt qua 24:00)
                if (c.Facility != null && !BookingRules.IsWithinOpenHours(c.Facility, dto.StartTime, dto.EndTime))
                {
                    return BookingResult.Failure($"Khung giờ đặt phải nằm trong giờ hoạt động của sân ({BookingRules.OpenHoursText(c.Facility)}). Khung giờ qua nửa đêm vui lòng đặt thành 2 đơn.");
                }

                // Khung giờ chưa có bảng giá thì không bán (tại quầy nhập giá riêng thì không cần bảng giá)
                if (!(totalAmountOverride > 0) && BookingRules.UnpricedError(c.Name, c.TimeSlots, dto.StartTime, dto.EndTime) is { } priceError)
                {
                    return BookingResult.Failure(isCounterBooking ? priceError + " Bạn có thể nhập giá riêng cho đơn tại quầy." : priceError);
                }

                if (totalAmountOverride > 0 && BookingRules.CounterPriceError(c.Name,
                        BookingRules.CalculatePrice(c.TimeSlots, dto.StartTime, dto.EndTime), totalAmountOverride.Value, priceReason) is { } reasonError)
                {
                    return BookingResult.Failure(reasonError);
                }

                // Khách online chỉ đặt theo ô trên lịch và ô chưa bắt đầu; tại quầy nhân viên được đặt giờ lẻ / vào giữa ca
                if (!isCounterBooking && c.Facility != null)
                {
                    var slotError = BookingRules.OnlineSlotError(c.Facility, dto.BookingDate, dto.StartTime, dto.EndTime, VnTime.Now);
                    if (slotError != null) return BookingResult.Failure(slotError);
                }
            }

            // Trong cùng 1 lần đặt không được chọn 2 khung chồng nhau trên cùng 1 sân, hoặc trên 2 sân dùng chung mặt sân
            var sharedCourts = await SharedCourtMap.LoadAsync(_unitOfWork.Context, court.FacilityId);
            for (int i = 0; i < items.Count; i++)
            {
                for (int j = i + 1; j < items.Count; j++)
                {
                    var a = items[i];
                    var b = items[j];
                    if (sharedCourts.SameGround(a.CourtId, b.CourtId) && a.BookingDate == b.BookingDate && a.StartTime < b.EndTime && b.StartTime < a.EndTime)
                    {
                        return BookingResult.Failure(a.CourtId == b.CourtId
                            ? $"Bạn đã chọn trùng khung giờ trên {courtById[a.CourtId].Name}."
                            : $"{courtById[a.CourtId].Name} và {courtById[b.CourtId].Name} dùng chung mặt sân nên không đặt cùng giờ được.");
                    }
                }
            }

            // 3. Tính tiền dịch vụ tiện ích đính kèm (nếu khách chọn) — chỉ nhận dịch vụ đang áp dụng của đúng cụm sân
            decimal servicesTotal = 0;
            var serviceDetails = new List<BookingServiceDetail>();
            if (first.SelectedServiceIds != null && first.SelectedServiceIds.Any())
            {
                var selectedIds = first.SelectedServiceIds.Distinct().ToList();
                var services = await _unitOfWork.FacilityServices.Query()
                    .Where(s => selectedIds.Contains(s.Id) && s.FacilityId == court.FacilityId && s.IsActive)
                    .ToListAsync();

                foreach (var s in services)
                {
                    var quantity = BookingRules.ServiceQuantity(first.ServiceQuantities, s.Id);
                    servicesTotal += s.Price * quantity;
                    serviceDetails.Add(new BookingServiceDetail
                    {
                        FacilityServiceId = s.Id,
                        Quantity = quantity,
                        SubTotal = s.Price * quantity
                    });
                }
            }

            var groupCode = items.Count > 1 ? BookingRules.NewGroupCode() : null;

            // Ưu đãi hạng thành viên: khách tự đặt online được giảm % tiền sân theo chi tiêu 12 tháng gần nhất.
            // Đơn tại quầy không áp dụng (chủ sân tự nhập giá).
            var member = isCounterBooking ? MemberStatus.None
                : await Membership.GetStatusAsync(_unitOfWork.Context, first.CustomerId, DateTime.UtcNow);

            // 4. BẮT ĐẦU TRANSACTION VỚI ISOLATION LEVEL SERIALIZABLE (CHỐNG TRÙNG LỊCH)
            // Transaction chưa Commit sẽ tự Rollback khi bị Dispose (kể cả khi SQL Server đã hủy giao dịch do deadlock).
            await using var transaction = await _unitOfWork.BeginTransactionAsync(IsolationLevel.Serializable);

            try
            {
                if (!isCounterBooking)
                {
                    var holdLimitError = await CheckHoldLimitAsync(first.CustomerId);
                    if (holdLimitError != null) return BookingResult.Failure(holdLimitError);
                }

                // Các yêu cầu đặt cùng cụm sân, cùng ngày xếp hàng lần lượt. Không có khóa này, nhiều người tranh 1 giờ
                // sẽ deadlock lẫn nhau và có thể tất cả cùng bị từ chối dù sân vẫn trống (nhất là sân ghép).
                await AppLock.AcquireAsync(_unitOfWork.Context, AppLock.BookingDay(court.FacilityId, first.BookingDate));

                // Kiểm tra hết mọi sân trước rồi mới tạo đơn: thiếu 1 sân là không giữ sân nào
                foreach (var dto in items)
                {
                    var c = courtById[dto.CourtId];

                    // Sân đang có lịch bảo trì trong khung giờ này thì không nhận đặt
                    var maintenance = await _unitOfWork.Bookings.FindMaintenanceAsync(dto.CourtId, dto.BookingDate, dto.StartTime, dto.EndTime);
                    if (maintenance != null)
                    {
                        return BookingResult.Failure($"{c.Name} có lịch bảo trì {BookingRules.MaintenanceText(maintenance)}"
                            + (string.IsNullOrWhiteSpace(maintenance.Reason) ? "" : $" ({maintenance.Reason})")
                            + ". Vui lòng chọn sân hoặc khung giờ khác.");
                    }

                    // Kiểm tra xung đột thời gian với các đơn CÒN HIỆU LỰC:
                    // đã xác nhận / đã thanh toán / đang trong thời hạn giữ chỗ. Đơn hủy và đơn giữ chỗ quá hạn không chặn.
                    var overlap = await _unitOfWork.Bookings.FindOverlappingBookingAsync(
                        dto.CourtId, dto.BookingDate, dto.StartTime, dto.EndTime);

                    if (overlap != null)
                    {
                        _logger.LogWarning("Phát hiện xung đột đặt sân: Court {CourtId}, Date {Date}, Time {Start}-{End}",
                            dto.CourtId, dto.BookingDate, dto.StartTime, dto.EndTime);
                        var where = $"{c.Name} {BookingRules.Hm(dto.StartTime)}–{BookingRules.Hm(dto.EndTime)}";
                        if (overlap.CourtId != dto.CourtId)
                        {
                            return BookingResult.Failure($"Khung giờ {where} không đặt được vì {overlap.CourtName} dùng chung mặt sân đang có "
                                + (isCounterBooking ? $"đơn #BK-{overlap.BookingId}." : "người đặt. Vui lòng chọn khung giờ khác."));
                        }
                        return BookingResult.Failure(isCounterBooking
                            ? $"Khung giờ {where} đã có người đặt trước hoặc đang được giữ chỗ."
                            : $"Rất tiếc! Khung giờ {where} vừa có người đặt hoặc đang trong {BookingRules.HoldMinutes} phút giữ chỗ thanh toán. Vui lòng chọn khung giờ khác.");
                    }
                }

                var created = new List<Booking>();
                foreach (var dto in items)
                {
                    var c = courtById[dto.CourtId];

                    // Tính tiền sân theo bảng giá khung giờ (chủ sân đặt tại quầy được phép nhập giá riêng)
                    decimal? listed = BookingRules.CalculatePrice(c.TimeSlots, dto.StartTime, dto.EndTime);
                    decimal courtAmount = totalAmountOverride.HasValue && totalAmountOverride.Value > 0
                        ? totalAmountOverride.Value
                        : listed ?? throw new InvalidOperationException("Khung giờ chưa có giá (đã kiểm tra ở bước trên).");
                    decimal discount = MembershipPolicy.DiscountFor(member.Tier, courtAmount);

                    bool isFirst = created.Count == 0;
                    var booking = new Booking
                    {
                        CustomerId = dto.CustomerId ?? first.CustomerId ?? throw new InvalidOperationException("Thiếu mã khách hàng cho đơn đặt sân."),
                        CustomerName = dto.CustomerName ?? first.CustomerName,
                        CustomerPhone = dto.CustomerPhone ?? first.CustomerPhone,
                        Note = dto.Note ?? first.Note,
                        CourtId = dto.CourtId,
                        BookingDate = dto.BookingDate,
                        StartTime = dto.StartTime,
                        EndTime = dto.EndTime,
                        TotalAmount = courtAmount - discount + (isFirst ? servicesTotal : 0),
                        MemberTier = discount > 0 ? member.Tier : null,
                        DiscountAmount = discount,
                        ListedAmount = listed,
                        PriceReason = isCounterBooking && listed != courtAmount ? priceReason : null,
                        Status = isCounterBooking ? BookingStatus.Confirmed : BookingStatus.Pending,
                        PaymentStatus = isPaid ? PaymentStatus.Paid : PaymentStatus.Unpaid,
                        PaymentMethod = isPaid ? "Tiền mặt tại quầy" : null,
                        PaidAt = isPaid ? DateTime.UtcNow : null,
                        CreatedAt = DateTime.UtcNow,
                        IsCounterBooking = isCounterBooking,
                        GroupCode = groupCode,
                        ServiceDetails = isFirst ? serviceDetails : new List<BookingServiceDetail>()
                    };

                    await _unitOfWork.Bookings.AddAsync(booking);
                    created.Add(booking);
                }

                await _unitOfWork.CompleteAsync();
                if (isCounterBooking)
                {
                    foreach (var b in created)
                    {
                        await BookingAudit.AddAsync(_unitOfWork.Context, b.Id, actorId, BookingLogAction.CounterCreated,
                            $"{b.CustomerName} {b.CustomerPhone} · {b.TotalAmount:N0}đ"
                            + (b.PriceReason == null ? "" : $" (niêm yết {b.ListedAmount:N0}đ: {b.PriceReason})")
                            + (isPaid ? "" : " · chưa thu tiền"));
                        if (isPaid)
                            await BookingAudit.AddAsync(_unitOfWork.Context, b.Id, actorId, BookingLogAction.CashCollected, $"Thu {b.TotalAmount:N0}đ", b.TotalAmount);
                    }
                    await _unitOfWork.CompleteAsync();
                }
                await transaction.CommitAsync();

                _logger.LogInformation("Đặt sân thành công! {Count} đơn {Ids}, nhóm {Group}, tổng {Total}",
                    created.Count, string.Join(",", created.Select(b => b.Id)), groupCode, created.Sum(b => b.TotalAmount));

                if (!isCounterBooking)
                {
                    var lead = created[0];
                    var lines = string.Join("; ", created.Select(b =>
                        $"{courtById[b.CourtId].Name} {b.BookingDate:dd/MM} {BookingRules.Hm(b.StartTime)}–{BookingRules.Hm(b.EndTime)}"));
                    await _notifications.NotifyFacilityOwnerAsync(court.FacilityId,
                        created.Count == 1
                            ? $"Đơn mới #BK-{lead.Id} · {court.Name}"
                            : $"Đơn nhóm {groupCode} · {created.Count} sân",
                        $"{lead.CustomerName} ({lead.CustomerPhone}) đặt {lines}, tổng {created.Sum(b => b.TotalAmount):N0}đ. Đơn đang chờ khách thanh toán.",
                        $"/Owner/Facility/Bookings?facilityId={court.FacilityId}&q={(created.Count == 1 ? lead.Id.ToString() : groupCode)}",
                        "bi-calendar-plus", "green");
                }

                string message = created.Count == 1
                    ? (isCounterBooking ? "Đặt sân tại quầy thành công!" : "Đặt sân thành công! Vui lòng tiến hành thanh toán để giữ chỗ.")
                    : (isCounterBooking
                        ? $"Đặt tại quầy thành công {created.Count} sân!"
                        : $"Đã giữ chỗ {created.Count} sân (mã nhóm {groupCode})! Vui lòng thanh toán 1 lần cho cả nhóm để hoàn tất.");
                return BookingResult.Success(created, message);
            }
            catch (Exception ex) when (IsConcurrencyConflict(ex))
            {
                _unitOfWork.Context.ChangeTracker.Clear();
                _logger.LogWarning(ex, "Xung đột đồng thời khi đặt sân {CourtIds}", string.Join(",", courtIds));
                return BookingResult.Failure("Khung giờ này vừa có người khác đặt cùng lúc. Vui lòng chọn lại khung giờ.");
            }
            catch (Exception ex)
            {
                _unitOfWork.Context.ChangeTracker.Clear();
                _logger.LogError(ex, "Lỗi xảy ra trong quá trình đặt sân {CourtIds}", string.Join(",", courtIds));
                return BookingResult.Failure("Đã có lỗi xảy ra trong quá trình đặt sân. Vui lòng thử lại.");
            }
        }

        /// <summary>
        /// Chống 1 tài khoản đặt liên tục để khóa hết khung giờ: giới hạn số lượt giữ chỗ chưa thanh toán
        /// (đặt nhiều sân trong 1 lần chỉ tính 1 lượt). Trả về lý do từ chối, null nếu được đặt tiếp.
        /// Gọi trong transaction đặt sân: khóa theo từng khách giữ tới lúc commit, nên nhiều yêu cầu gửi cùng lúc
        /// của 1 tài khoản phải xếp hàng và đếm đúng các lượt vừa tạo trước đó.
        /// </summary>
        private async Task<string?> CheckHoldLimitAsync(string? customerId)
        {
            if (string.IsNullOrEmpty(customerId)) return null;
            var db = _unitOfWork.Context;

            await AppLock.AcquireAsync(db, $"booking-hold:{customerId}");

            // READCOMMITTED: chỉ đọc đếm, không giữ khóa phạm vi của Serializable trên đơn của khách
            var holdThreshold = BookingRules.HoldThreshold(DateTime.UtcNow);
            var holds = await db.Bookings
                .FromSqlInterpolated($"SELECT * FROM Bookings WITH (READCOMMITTED) WHERE CustomerId = {customerId}")
                .AsNoTracking()
                .Where(b => b.Status == BookingStatus.Pending
                            && b.PaymentStatus == PaymentStatus.Unpaid
                            && b.CreatedAt >= holdThreshold)
                .Select(b => new { b.Id, b.GroupCode })
                .ToListAsync();
            var activeHolds = BookingRules.CountHoldGroups(holds.Select(h => (h.Id, h.GroupCode)));
            if (activeHolds >= MaxActiveHoldsPerCustomer)
                return $"Bạn đang có {activeHolds} lượt giữ chỗ chưa thanh toán. Vui lòng thanh toán hoặc hủy bớt (vào Lịch đặt của tôi) trước khi đặt thêm.";

            // Giữ chỗ rồi bỏ, lặp lại cả ngày, cũng khóa được sân của người khác: đếm lượt quá hạn và lượt khách tự hủy khi chưa trả tiền
            var since = DateTime.UtcNow.AddHours(-24);
            var abandoned = await db.Bookings
                .FromSqlInterpolated($"SELECT * FROM Bookings WITH (READCOMMITTED) WHERE CustomerId = {customerId}")
                .AsNoTracking()
                .Where(b => b.Status == BookingStatus.Cancelled && b.PaymentStatus == PaymentStatus.Unpaid
                            && !b.IsCounterBooking && b.CreatedAt >= since)
                .Select(b => new { b.Id, b.GroupCode, Expired = b.PaymentNote == ExpiredHoldNote })
                .ToListAsync();
            // Sân hủy hoặc ghi nhận không đến thì không tính là khách bỏ giữ chỗ
            var ids = abandoned.Where(h => !h.Expired).Select(h => h.Id).ToList();
            var byCustomer = ids.Count == 0 ? new List<int>() : await db.BookingLogs
                .FromSqlRaw("SELECT * FROM BookingLogs WITH (READCOMMITTED)")
                .AsNoTracking()
                .Where(l => ids.Contains(l.BookingId) && l.Action == BookingLogAction.CancelledByCustomer)
                .Select(l => l.BookingId).ToListAsync();
            return BookingRules.CountHoldGroups(abandoned.Where(h => h.Expired || byCustomer.Contains(h.Id)).Select(h => (h.Id, h.GroupCode))) >= PaymentPolicy.MaxAbandonedHoldsPerDay
                ? $"Trong 24 giờ qua bạn đã giữ chỗ {PaymentPolicy.MaxAbandonedHoldsPerDay} lượt mà không thanh toán nên tạm thời chưa đặt online được. Vui lòng thử lại sau hoặc gọi trực tiếp cho sân."
                : null;
        }

        /// <summary>
        /// Xung đột đồng thời: RowVersion không khớp, hoặc SQL Server chọn giao dịch này làm nạn nhân deadlock (1205)
        /// khi 2 giao dịch Serializable cùng tranh 1 khung giờ.
        /// </summary>
        private static bool IsConcurrencyConflict(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is DbUpdateConcurrencyException) return true;
                if (e is SqlException sql && sql.Number is 1205 or 50001) return true; // 50001: hết giờ chờ khóa AppLock
            }
            return false;
        }

        /// <summary>
        /// Lấy ma trận các slot thời gian (1 tiếng / slot) của 1 sân con trong ngày
        /// </summary>
        public async Task<CourtScheduleMatrixViewModel> GetCourtScheduleMatrixAsync(int courtId, DateOnly date)
        {
            var court = await _unitOfWork.Courts.Query()
                .Include(c => c.Facility)
                    .ThenInclude(f => f!.SportType)
                .Include(c => c.TimeSlots)
                .FirstOrDefaultAsync(c => c.Id == courtId);

            if (court == null)
            {
                throw new ArgumentException("Sân không tồn tại.");
            }

            var facility = court.Facility;
            var blocks = facility != null
                ? BookingRules.HourBlocks(facility)
                : BookingRules.HourBlocks(new Facility { OpeningTime = new TimeSpan(6, 0, 0), ClosingTime = new TimeSpan(22, 0, 0) });

            // Toàn bộ sân con đang hoạt động trong cụm (sân đang xem luôn có mặt, kể cả khi tạm ngưng) để khách chọn nhiều sân 1 lần
            var courts = await _unitOfWork.Courts.Query()
                .Include(c => c.TimeSlots)
                .Where(c => c.FacilityId == court.FacilityId && (c.IsActive || c.Id == courtId))
                .ToListAsync();
            courts = courts.OrderBy(c => c.Id == courtId ? 0 : 1).ThenBy(c => c.Name).ToList();

            // Chỉ lấy các đơn còn hiệu lực (đã loại đơn hủy và đơn giữ chỗ quá hạn)
            var bookings = await _unitOfWork.Bookings.GetBookingsByFacilityAndDateAsync(court.FacilityId, date);
            var shared = await SharedCourtMap.LoadAsync(_unitOfWork.Context, court.FacilityId);
            var maintenances = await _unitOfWork.Bookings.GetMaintenancesForDateAsync(shared.Expand(courts.Select(c => c.Id)), date);

            var rows = courts.Select(c => new CourtMatrixRow
            {
                CourtId = c.Id,
                CourtName = c.Name,
                SharedCourts = courts.Where(o => o.Id != c.Id && shared.SameGround(o.Id, c.Id)).OrderBy(o => o.Name).Select(o => (o.Id, o.Name)).ToList(),
                Slots = BuildSlots(c, blocks, date,
                    // Đơn của chính sân này đứng trước đơn của sân dùng chung mặt sân
                    bookings.Where(b => shared.SameGround(b.CourtId, c.Id)).OrderBy(b => b.CourtId == c.Id ? 0 : 1).ToList(),
                    maintenances.Where(m => shared.SameGround(m.CourtId, c.Id)).ToList())
            }).ToList();
            var slots = rows.First(r => r.CourtId == courtId).Slots;

            // Lấy các sân khác trong cùng cụm để khách tiện chuyển đổi sân
            var otherCourts = courts.Where(c => c.IsActive).OrderBy(c => c.Name).ToList();

            // Lấy danh sách dịch vụ tiện ích có thể đặt kèm tại cụm sân
            var availableServices = await _unitOfWork.FacilityServices.Query()
                .Where(s => s.FacilityId == court.FacilityId && s.IsActive)
                .ToListAsync();

            return new CourtScheduleMatrixViewModel
            {
                FacilityId = court.FacilityId,
                FacilityName = court.Facility?.Name ?? string.Empty,
                FacilityAddress = court.Facility?.Address ?? string.Empty,
                CourtId = court.Id,
                CourtName = court.Name,
                SportTypeName = court.Facility?.SportType?.Name ?? "Thể thao",
                SelectedDate = date,
                Slots = slots,
                OtherCourtsInFacility = otherCourts,
                AvailableServices = availableServices,
                Courts = rows
            };
        }

        /// <summary>
        /// Các ô 1 tiếng của 1 sân trong ngày: đã qua / đã đặt / đang giữ chỗ / bảo trì / còn trống.
        /// Sân đang tạm ngưng thì mọi ô còn lại đều hiện là bảo trì.
        /// </summary>
        private static List<TimeSlotMatrixDto> BuildSlots(Court court, List<(TimeSpan Start, TimeSpan End)> blocks, DateOnly date,
            List<Booking> bookings, List<CourtMaintenance> maintenances)
        {
            var now = VnTime.Now;

            var slots = new List<TimeSlotMatrixDto>();
            int slotIndex = 1;

            // Duyệt từng block 1 tiếng trong các đoạn giờ hoạt động (sân mở qua đêm có 2 đoạn: 00:00→giờ đóng, giờ mở→24:00)
            foreach (var (time, slotEnd) in blocks)
            {
                // Giá hiển thị = đúng số tiền sẽ bị tính khi đặt block này (dùng chung hàm tính giá với lúc tạo đơn)
                decimal? slotPrice = BookingRules.CalculatePrice(court.TimeSlots, time, slotEnd);
                bool isPeak = court.TimeSlots.Any()
                    ? court.TimeSlots.Any(t => t.IsPeakHour && t.StartTime < slotEnd && t.EndTime > time)
                    : time.Hours >= 17 && time.Hours <= 20;

                var matrixSlot = new TimeSlotMatrixDto
                {
                    SlotIndex = slotIndex++,
                    StartTime = time,
                    EndTime = slotEnd,
                    Price = slotPrice ?? 0,
                    IsPeakHour = isPeak,
                    Availability = SlotAvailability.Available
                };

                // Ô đã bắt đầu coi như đã qua: khách online không đặt được nữa (cùng quy tắc với OnlineSlotError)
                if (BookingRules.IsSlotStarted(date, time, now))
                {
                    matrixSlot.Availability = SlotAvailability.PastTime;
                }
                else
                {
                    var matchedBooking = bookings.FirstOrDefault(b => time < b.EndTime && slotEnd > b.StartTime);
                    var maintenance = BookingRules.FindMaintenance(maintenances, date, time, slotEnd);

                    if (matchedBooking != null)
                    {
                        matrixSlot.BookingId = matchedBooking.Id;
                        matrixSlot.BookedByCustomerName = matchedBooking.Customer?.FullName ?? "Đã đặt";
                        matrixSlot.BookingStatus = matchedBooking.Status;
                        if (matchedBooking.CourtId != court.Id) matrixSlot.SharedCourtName = matchedBooking.Court?.Name;

                        // Còn đang giữ chỗ chờ thanh toán => PendingPayment; còn lại (đã xác nhận/đã trả tiền) => Booked
                        bool isHolding = matchedBooking.Status == BookingStatus.Pending
                                         && matchedBooking.PaymentStatus != PaymentStatus.Paid;
                        matrixSlot.Availability = isHolding ? SlotAvailability.PendingPayment : SlotAvailability.Booked;
                    }
                    else if (!court.IsActive)
                    {
                        matrixSlot.Availability = SlotAvailability.Maintenance;
                        matrixSlot.MaintenanceReason = "Sân tạm ngưng hoạt động";
                    }
                    else if (maintenance != null)
                    {
                        matrixSlot.Availability = SlotAvailability.Maintenance;
                        matrixSlot.MaintenanceReason = string.IsNullOrWhiteSpace(maintenance.Reason) ? "Bảo trì" : maintenance.Reason;
                    }
                    else if (slotPrice == null)
                    {
                        matrixSlot.Availability = SlotAvailability.Unpriced;
                    }
                }

                slots.Add(matrixSlot);
            }
            return slots;
        }

        /// <summary>
        /// Lấy bảng biểu thời gian (Timeline Schedule Board) của toàn bộ các sân trong cụm
        /// </summary>
        public async Task<FacilityTimelineScheduleViewModel> GetFacilityTimelineScheduleAsync(int facilityId, DateOnly date)
        {
            var facility = await _unitOfWork.Facilities.Query()
                .Include(f => f.Courts)
                .Include(f => f.SportType)
                .FirstOrDefaultAsync(f => f.Id == facilityId);

            if (facility == null)
            {
                throw new ArgumentException("Cụm sân không tồn tại.");
            }

            // Chỉ lấy các đơn còn hiệu lực (đã loại đơn hủy và đơn giữ chỗ quá hạn)
            var bookings = await _unitOfWork.Bookings.GetBookingsByFacilityAndDateAsync(facilityId, date);

            var courtBookings = new Dictionary<int, List<Booking>>();
            foreach (var court in facility.Courts)
            {
                courtBookings[court.Id] = bookings.Where(b => b.CourtId == court.Id).ToList();
            }

            var timelineHours = BookingRules.HourBlocks(facility).Select(b => b.Start).ToList();

            var maintenances = await _unitOfWork.Bookings.GetMaintenancesForDateAsync(facility.Courts.Select(c => c.Id), date);
            var shared = await SharedCourtMap.LoadAsync(_unitOfWork.Context, facilityId);

            return new FacilityTimelineScheduleViewModel
            {
                Facility = facility,
                SelectedDate = date,
                TimelineHours = timelineHours,
                CourtBookings = courtBookings,
                CourtMaintenances = facility.Courts.ToDictionary(c => c.Id, c => maintenances.Where(m => shared.SameGround(m.CourtId, c.Id)).ToList()),
                SharedCourts = shared
            };
        }

        /// <summary>
        /// Kiểm tra đơn còn được phép thanh toán hay không.
        /// </summary>
        public async Task<BookingResult> CheckPayableAsync(int bookingId)
        {
            var booking = await _unitOfWork.Bookings.GetByIdAsync(bookingId);
            return await EvaluatePayableAsync(booking);
        }

        /// <summary>
        /// Đơn chỉ được thanh toán online khi đang chờ thanh toán, còn trong thời hạn giữ chỗ và chưa tới giờ chơi.
        /// Đơn Pending quá hạn sẽ bị hủy ngay tại đây.
        /// </summary>
        private async Task<BookingResult> EvaluatePayableAsync(Booking? booking)
        {
            if (booking == null)
            {
                return BookingResult.Failure("Đơn đặt sân không tồn tại.");
            }

            if (booking.PaymentStatus == PaymentStatus.Paid)
            {
                return BookingResult.Failure($"Đơn #BK-{booking.Id} đã được thanh toán trước đó.", booking);
            }

            if (booking.Status == BookingStatus.Cancelled)
            {
                return BookingResult.Failure($"Đơn #BK-{booking.Id} đã bị hủy nên không thể thanh toán. Vui lòng đặt lại khung giờ khác.", booking);
            }

            if (booking.Status == BookingStatus.Completed)
            {
                return BookingResult.Failure($"Đơn #BK-{booking.Id} đã hoàn thành.", booking);
            }

            if (booking.Status == BookingStatus.Confirmed)
            {
                return BookingResult.Failure($"Đơn #BK-{booking.Id} đã được sân giữ chỗ, vui lòng thanh toán tại quầy khi đến sân.", booking);
            }

            if (BookingRules.IsHoldExpired(booking, DateTime.UtcNow))
            {
                booking.Status = BookingStatus.Cancelled;
                booking.CancelledAt ??= DateTime.UtcNow; // giống job dọn đơn quá hạn: luôn ghi thời điểm hủy
                booking.PaymentNote ??= ExpiredHoldNote;
                try
                {
                    await _unitOfWork.CompleteAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    // Job dọn đơn quá hạn vừa hủy đơn này trước — kết quả như nhau, chỉ cần nạp lại trạng thái.
                    await _unitOfWork.Context.Entry(booking).ReloadAsync();
                }

                return BookingResult.Failure(
                    $"Đơn giữ chỗ #BK-{booking.Id} đã quá thời hạn {BookingRules.HoldMinutes} phút và đã bị hủy. Khung giờ này đã được mở lại cho người khác.",
                    booking);
            }

            if (BookingRules.StartsAt(booking) <= VnTime.Now)
            {
                return BookingResult.Failure($"Đơn #BK-{booking.Id} đã tới giờ chơi nên không thanh toán online được nữa. Nếu bạn đang ở sân, hãy trả tiền tại quầy.", booking);
            }

            return BookingResult.Success(booking, string.Empty);
        }

        // Hủy đơn + hoàn tiền tự động vào ví nằm ở PaymentService.CancelBookingAsync (PaymentService.Cancel.cs).

        /// <summary>Chủ sân xác nhận đã hoàn tiền cho khách.</summary>
        public async Task<BookingResult> MarkRefundedAsync(int bookingId, string? note, string? actorId = null)
        {
            var booking = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null) return BookingResult.Failure("Đơn đặt sân không tồn tại.");
            if (booking.PaymentStatus != PaymentStatus.RefundPending)
            {
                return BookingResult.Failure($"Đơn #BK-{bookingId} không có yêu cầu hoàn tiền đang chờ.");
            }

            booking.PaymentStatus = PaymentStatus.Refunded;
            booking.RefundedAt = DateTime.UtcNow;
            booking.RefundNote = string.IsNullOrWhiteSpace(note) ? "Đã hoàn tiền qua chuyển khoản" : note.Trim();
            await BookingAudit.AddAsync(_unitOfWork.Context, bookingId, actorId, BookingLogAction.Refunded, $"Hoàn {booking.RefundAmount:N0}đ · {booking.RefundNote}");
            try
            {
                await _unitOfWork.CompleteAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                _unitOfWork.Context.ChangeTracker.Clear();
                return BookingResult.Failure("Đơn vừa được cập nhật ở nơi khác. Vui lòng tải lại trang.");
            }

            await _notifications.NotifyUserAsync(booking.CustomerId, $"Đã hoàn {booking.RefundAmount:N0}đ cho đơn #BK-{booking.Id}",
                $"{booking.Court?.Facility?.Name}: {booking.RefundNote}.",
                $"/Booking/Confirmation?bookingId={booking.Id}", "bi-cash-stack", "green", sendEmail: true);
            return BookingResult.Success(booking, $"Đã ghi nhận hoàn tiền cho đơn #BK-{bookingId}.");
        }

        /// <summary>
        /// Chi tiết đơn đặt sân
        /// </summary>
        public async Task<Booking?> GetBookingByIdAsync(int bookingId)
        {
            return await _unitOfWork.Bookings.GetBookingDetailAsync(bookingId);
        }

        /// <summary>
        /// Lấy danh sách đơn đặt sân của khách hàng
        /// </summary>
        public async Task<List<Booking>> GetCustomerBookingsAsync(string customerId)
        {
            return await _unitOfWork.Bookings.GetCustomerBookingsAsync(customerId);
        }

        /// <summary>
        /// Cập nhật trạng thái đơn đặt sân (dành cho Chủ sân duyệt / xác nhận thu tiền mặt).
        /// Chỉ nhận các bước chuyển hợp lệ (<see cref="BookingRules.CanChangeStatus"/>); hủy đơn đi qua PaymentService.CancelBookingAsync.
        /// Nếu đơn đang KHÔNG còn hiệu lực (đã hủy / giữ chỗ quá hạn) mà được kích hoạt lại,
        /// phải kiểm tra trùng lịch trước để không đè lên đơn của người khác.
        /// </summary>
        public async Task<BookingResult> UpdateBookingStatusAsync(int bookingId, BookingStatus status, PaymentStatus? paymentStatus = null, string? actorId = null)
        {
            var booking = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null)
            {
                return BookingResult.Failure("Đơn đặt sân không tồn tại.");
            }

            // Màn hình chủ sân chỉ được xác nhận "đã thu tiền"; các trạng thái hoàn tiền đi qua luồng Hủy / Hoàn tiền riêng
            if (paymentStatus.HasValue && paymentStatus.Value != PaymentStatus.Paid)
            {
                return BookingResult.Failure("Trạng thái thanh toán không hợp lệ.");
            }
            if (status == BookingStatus.Cancelled)
            {
                return BookingResult.Failure("Vui lòng dùng nút Hủy đơn để hủy và hoàn tiền cho khách.");
            }

            bool collecting = paymentStatus == PaymentStatus.Paid && booking.PaymentStatus != PaymentStatus.Paid;

            // Thu tiền sau khi đã chơi xong: chỉ đổi phần thanh toán, đơn vẫn là Hoàn thành
            if (collecting && booking.Status == BookingStatus.Completed)
            {
                status = BookingStatus.Completed;
            }

            if (!BookingRules.CanChangeStatus(booking.Status, status))
            {
                return BookingResult.Failure($"Đơn #BK-{bookingId} đang \"{BookingRules.StatusText(booking.Status)}\", không chuyển sang \"{BookingRules.StatusText(status)}\" được.");
            }

            if (booking.Status == BookingStatus.Cancelled)
            {
                var byCustomer = await BookingAudit.CancelledByCustomerAsync(_unitOfWork.Context, new[] { booking });
                var reopenBlock = BookingRules.GetReopenBlockReason(booking, byCustomer.Contains(booking.Id), VnTime.Now);
                if (reopenBlock != null) return BookingResult.Failure(reopenBlock);
            }

            if (status == BookingStatus.Completed && booking.Status != BookingStatus.Completed
                && BookingRules.StartsAt(booking) > VnTime.Now)
            {
                return BookingResult.Failure($"Đơn #BK-{bookingId} chưa tới giờ chơi nên chưa thể đánh dấu hoàn thành.");
            }

            var now = DateTime.UtcNow;
            bool wasActive = BookingRules.IsActiveNow(booking, now);
            bool wasCancelled = booking.Status == BookingStatus.Cancelled;
            bool statusChanged = booking.Status != status;

            booking.Status = status;
            if (wasCancelled)
            {
                // Mở lại đơn đã hủy: tiền chưa trả lại khách thì đơn trở lại "đã thanh toán", xóa các dấu vết của lần hủy
                if (booking.PaymentStatus == PaymentStatus.RefundPending) booking.PaymentStatus = PaymentStatus.Paid;
                booking.RefundAmount = null;
                booking.RefundNote = null;
                booking.CancelledAt = null;
                booking.PaymentNote = null;
            }
            if (collecting)
            {
                booking.PaymentStatus = PaymentStatus.Paid;
                if (booking.PaidAt == null)
                {
                    booking.PaidAt = now;
                    booking.PaymentMethod ??= "Tiền mặt tại quầy";
                }
            }

            var db = _unitOfWork.Context;
            if (wasCancelled)
                await BookingAudit.AddAsync(db, bookingId, actorId, BookingLogAction.Reopened);
            else if (statusChanged && status == BookingStatus.Completed)
                await BookingAudit.AddAsync(db, bookingId, actorId, BookingLogAction.Completed);
            else if (statusChanged && !collecting)
                await BookingAudit.AddAsync(db, bookingId, actorId, BookingLogAction.Confirmed);
            if (collecting)
                await BookingAudit.AddAsync(db, bookingId, actorId, BookingLogAction.CashCollected, $"Thu {booking.TotalAmount:N0}đ", booking.TotalAmount);

            bool isActiveAfter = BookingRules.IsActiveNow(booking, now);

            IDbContextTransaction? transaction = null;
            try
            {
                if (!wasActive && isActiveAfter)
                {
                    transaction = await _unitOfWork.BeginTransactionAsync(IsolationLevel.Serializable);
                    var slotError = await ReactivationErrorAsync(booking);
                    if (slotError != null)
                    {
                        _unitOfWork.Context.ChangeTracker.Clear();
                        return BookingResult.Failure(slotError);
                    }
                }

                await _unitOfWork.CompleteAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch (Exception ex) when (IsConcurrencyConflict(ex))
            {
                _unitOfWork.Context.ChangeTracker.Clear();
                return BookingResult.Failure("Đơn đặt sân vừa được cập nhật ở nơi khác. Vui lòng tải lại trang và thử lại.");
            }
            finally
            {
                if (transaction != null)
                {
                    await transaction.DisposeAsync();
                }
            }

            _logger.LogInformation("Cập nhật đơn đặt sân {BookingId}: Status={Status}, Payment={Payment}",
                bookingId, status, paymentStatus);

            if (status == BookingStatus.Completed && booking.PaymentStatus == PaymentStatus.Paid && (statusChanged || collecting))
                await Membership.NotifyTierUpAsync(db, _notifications, new[] { booking }, DateTime.UtcNow);

            // Khách đã nhận tin "đơn bị hủy": đơn có hiệu lực trở lại thì phải báo, không thì khách không tới
            if (wasCancelled && !booking.IsCounterBooking)
            {
                await _notifications.NotifyUserAsync(booking.CustomerId, $"Đơn #BK-{booking.Id} đã được mở lại",
                    $"{WhereText(booking)}. Đơn có hiệu lực trở lại, bạn vẫn giữ sân này."
                    + (booking.PaymentStatus == PaymentStatus.Paid ? " Tiền đã thanh toán được giữ nguyên." : $" Vui lòng trả {booking.TotalAmount:N0}đ tại quầy khi đến sân."),
                    $"/Booking/Confirmation?bookingId={booking.Id}", "bi-arrow-clockwise", "green", sendEmail: true);
            }

            return BookingResult.Success(booking, collecting
                ? $"Đã ghi nhận thu {booking.TotalAmount:N0}đ cho đơn #BK-{bookingId}."
                : wasCancelled
                    ? $"Đã mở lại đơn #BK-{bookingId}."
                    : $"Cập nhật đơn đặt sân #BK-{bookingId} thành công!");
        }

        /// <summary>
        /// Lý do không đưa được một đơn đã hết hiệu lực về lại khung giờ cũ (đã có đơn khác hoặc sân bảo trì); null nếu được.
        /// Gọi trong transaction Serializable để không ai đặt chen vào giữa lúc kiểm tra và lúc lưu.
        /// </summary>
        private async Task<string?> ReactivationErrorAsync(Booking booking)
        {
            var overlap = await _unitOfWork.Bookings.FindOverlappingBookingAsync(
                booking.CourtId, booking.BookingDate, booking.StartTime, booking.EndTime, excludeBookingId: booking.Id);
            if (overlap != null)
                return $"Không khôi phục được đơn #BK-{booking.Id} vì khung giờ này đã có đơn #BK-{overlap.BookingId}"
                    + (overlap.CourtId == booking.CourtId ? "." : $" ở {overlap.CourtName} (dùng chung mặt sân).");

            var maintenance = await _unitOfWork.Bookings.FindMaintenanceAsync(booking.CourtId, booking.BookingDate, booking.StartTime, booking.EndTime);
            return maintenance == null ? null
                : $"Không khôi phục được đơn #BK-{booking.Id} vì sân có lịch bảo trì {BookingRules.MaintenanceText(maintenance)}.";
        }

        private static string WhereText(Booking b) =>
            $"{b.Court?.Facility?.Name} · {b.Court?.Name} · {b.BookingDate:dd/MM} {BookingRules.Hm(b.StartTime)}–{BookingRules.Hm(b.EndTime)}";

        private const string NoShowNote = "Khách không đến sân";

        public async Task<BookingResult> UndoNoShowAsync(int bookingId, string? actorId)
        {
            var booking = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null) return BookingResult.Failure("Đơn đặt sân không tồn tại.");

            var block = BookingRules.GetUndoNoShowBlockReason(booking);
            if (block != null) return BookingResult.Failure(block);

            bool wasCancelled = booking.Status == BookingStatus.Cancelled; // đơn chưa thu tiền bị hủy lúc ghi nhận
            bool ended = BookingRules.EndsAt(booking) <= VnTime.Now;

            await using var transaction = await _unitOfWork.BeginTransactionAsync(IsolationLevel.Serializable);
            try
            {
                if (wasCancelled)
                {
                    var slotError = await ReactivationErrorAsync(booking);
                    if (slotError != null)
                    {
                        _unitOfWork.Context.ChangeTracker.Clear();
                        return BookingResult.Failure(slotError);
                    }
                    booking.CancelledAt = null;
                    if (booking.PaymentNote == NoShowNote) booking.PaymentNote = null;
                }
                booking.NoShowAt = null;
                booking.Status = ended ? BookingStatus.Completed : BookingStatus.Confirmed;
                await BookingAudit.AddAsync(_unitOfWork.Context, bookingId, actorId, BookingLogAction.NoShowUndone,
                    booking.PaymentStatus == PaymentStatus.Paid ? null : $"Khôi phục đơn, chưa thu {booking.TotalAmount:N0}đ");
                await _unitOfWork.CompleteAsync();
                await transaction.CommitAsync();
            }
            catch (Exception ex) when (IsConcurrencyConflict(ex))
            {
                _unitOfWork.Context.ChangeTracker.Clear();
                return BookingResult.Failure("Đơn đặt sân vừa được cập nhật ở nơi khác. Vui lòng tải lại trang và thử lại.");
            }

            if (!booking.IsCounterBooking)
            {
                await _notifications.NotifyUserAsync(booking.CustomerId, $"Đơn #BK-{booking.Id}: sân đã bỏ ghi nhận không đến",
                    $"{WhereText(booking)}. Ghi nhận trước đó là nhầm lẫn" + (wasCancelled ? ", đơn đã được khôi phục." : "."),
                    $"/Booking/Confirmation?bookingId={booking.Id}", "bi-arrow-clockwise", "green");
            }
            return BookingResult.Success(booking, $"Đã bỏ ghi nhận không đến của đơn #BK-{bookingId}."
                + (booking.PaymentStatus == PaymentStatus.Paid ? "" : $" Đơn chưa thu tiền, hãy thu {booking.TotalAmount:N0}đ."));
        }

        public async Task<BookingResult> MarkNoShowAsync(int bookingId, string? actorId)
        {
            var booking = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null) return BookingResult.Failure("Đơn đặt sân không tồn tại.");

            var block = BookingRules.GetNoShowBlockReason(booking, VnTime.Now);
            if (block != null) return BookingResult.Failure(block);

            bool paid = booking.PaymentStatus == PaymentStatus.Paid;
            var now = DateTime.UtcNow;
            booking.NoShowAt = now;
            if (paid)
            {
                booking.Status = BookingStatus.Completed;
            }
            else
            {
                booking.Status = BookingStatus.Cancelled;
                booking.CancelledAt = now;
                booking.PaymentNote ??= NoShowNote;
            }
            await BookingAudit.AddAsync(_unitOfWork.Context, bookingId, actorId, BookingLogAction.NoShow,
                paid ? $"Giữ {booking.TotalAmount:N0}đ đã thanh toán" : "Chưa thanh toán, đơn được hủy");

            try
            {
                await _unitOfWork.CompleteAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                _unitOfWork.Context.ChangeTracker.Clear();
                return BookingResult.Failure("Đơn đặt sân vừa được cập nhật ở nơi khác. Vui lòng tải lại trang.");
            }

            if (!booking.IsCounterBooking)
            {
                await _notifications.NotifyUserAsync(booking.CustomerId, $"Đơn #BK-{booking.Id}: sân ghi nhận bạn không đến",
                    $"{WhereText(booking)}."
                    + (paid ? " Theo chính sách, tiền sân không được hoàn lại." : " Đơn đã được hủy.")
                    + " Nếu có nhầm lẫn, vui lòng liên hệ chủ sân.",
                    $"/Booking/Confirmation?bookingId={booking.Id}", "bi-person-x", "amber");
            }
            if (paid) await Membership.NotifyTierUpAsync(_unitOfWork.Context, _notifications, new[] { booking }, now);
            return BookingResult.Success(booking, paid
                ? $"Đã ghi nhận khách đơn #BK-{bookingId} không đến. Tiền đã thanh toán được giữ lại."
                : $"Đã ghi nhận khách đơn #BK-{bookingId} không đến và hủy đơn chưa thu tiền.");
        }

        /// <summary>
        /// Hủy toàn bộ đơn giữ chỗ quá hạn chưa thanh toán (chạy định kỳ bởi <see cref="ExpiredBookingCleanupService"/>).
        /// </summary>
        public async Task<int> ReleaseExpiredHoldsAsync(CancellationToken cancellationToken = default)
        {
            var threshold = BookingRules.HoldThreshold(DateTime.UtcNow);
            var note = ExpiredHoldNote;

            int released = await _unitOfWork.Context.Bookings
                .Where(b => b.Status == BookingStatus.Pending
                         && b.PaymentStatus == PaymentStatus.Unpaid
                         && b.CheckedInAt == null // khách đã vào sân (trả tiền tại quầy) thì không nhả sân
                         && b.CreatedAt < threshold)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(b => b.Status, BookingStatus.Cancelled)
                    .SetProperty(b => b.CancelledAt, DateTime.UtcNow)
                    .SetProperty(b => b.PaymentNote, b => b.PaymentNote ?? note),
                    cancellationToken);

            // Kèo ghép đội gắn với đơn đã bị hủy (kể cả đơn giữ chỗ vừa hết hạn) → đóng kèo
            await _unitOfWork.Context.MatchPosts
                .Where(p => p.Booking != null && p.Booking.Status == BookingStatus.Cancelled
                            && (p.Status == MatchPostStatus.Open || p.Status == MatchPostStatus.Full))
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, MatchPostStatus.Cancelled), cancellationToken);

            return released;
        }
    }
}
