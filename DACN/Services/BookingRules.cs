using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using DACN.Models;
using DACN.Models.DTOs;
using DACN.Models.Enums;

namespace DACN.Services
{
    /// <summary>
    /// Quy tắc nghiệp vụ dùng chung cho toàn bộ luồng đặt sân:
    /// thời hạn giữ chỗ, định nghĩa "đơn còn hiệu lực" (đang chiếm khung giờ) và cách tính giá.
    /// Mọi nơi kiểm tra trùng lịch / hiển thị lịch phải dùng chung các quy tắc này để không lệch nhau.
    /// </summary>
    public static class BookingRules
    {
        /// <summary>Thời gian giữ chỗ tối đa cho đơn chưa thanh toán (phút).</summary>
        public const int HoldMinutes = PaymentPolicy.HoldMinutes; // 15 phút, chỉnh ở PaymentPolicy

        /// <summary>Mốc thời gian (UTC): đơn Pending tạo trước mốc này coi như đã hết hạn giữ chỗ.</summary>
        public static DateTime HoldThreshold(DateTime utcNow) => utcNow.AddMinutes(-HoldMinutes);

        /// <summary>Khung giờ chỉ mở lại cho người khác sau khi hết hạn giữ chỗ thêm ngần này phút.</summary>
        public const int SlotReleaseGraceMinutes = 1;

        /// <summary>
        /// Mốc dùng khi kiểm tra trùng lịch: trễ hơn <see cref="HoldThreshold"/> 1 phút. Khách bấm thanh toán đúng giây cuối
        /// vẫn đang giữ sân trong lúc giao dịch chạy, nên người khác không thể đặt chen vào cùng khung giờ.
        /// (Job nền hủy đơn quá hạn thì khung giờ được mở ngay, không phải chờ thêm.)
        /// </summary>
        public static DateTime SlotReleaseThreshold(DateTime utcNow) => HoldThreshold(utcNow).AddMinutes(-SlotReleaseGraceMinutes);

        /// <summary>
        /// Đơn còn hiệu lực (đang chiếm khung giờ) — dùng được trong truy vấn EF Core:
        /// chưa bị hủy, và (đã được xác nhận / hoàn thành, hoặc đã thanh toán, hoặc khách đã vào sân,
        /// hoặc vẫn còn trong thời hạn giữ chỗ).
        /// </summary>
        public static Expression<Func<Booking, bool>> IsActive(DateTime holdThresholdUtc) =>
            b => b.Status != BookingStatus.Cancelled
                 && (b.Status != BookingStatus.Pending
                     || b.PaymentStatus != PaymentStatus.Unpaid
                     || b.CheckedInAt != null
                     || b.CreatedAt >= holdThresholdUtc);

        /// <summary>Đơn Pending chưa thanh toán đã quá thời hạn giữ chỗ (khách đã soát vé vào sân thì không tính).</summary>
        public static bool IsHoldExpired(Booking booking, DateTime utcNow) =>
            booking.Status == BookingStatus.Pending
            && booking.PaymentStatus == PaymentStatus.Unpaid
            && booking.CheckedInAt == null
            && booking.CreatedAt < HoldThreshold(utcNow);

        /// <summary>Phiên bản chạy trong bộ nhớ của <see cref="IsActive"/>.</summary>
        public static bool IsActiveNow(Booking booking, DateTime utcNow) =>
            booking.Status != BookingStatus.Cancelled && !IsHoldExpired(booking, utcNow);

        /// <summary>Câu mô tả chính sách hoàn tiền (dùng chung cho các trang).</summary>
        public static string RefundPolicyText =>
            $"Hủy trong {PaymentPolicy.FreeCancelMinutesAfterPayment} phút sau khi thanh toán (chưa tới giờ chơi) hoàn 100%. Sau đó: hủy trước giờ chơi ≥ {PaymentPolicy.FullRefundHours} tiếng hoàn 100%, từ {PaymentPolicy.PartialRefundHours} tới dưới {PaymentPolicy.FullRefundHours} tiếng hoàn {PaymentPolicy.PartialRefundPercent}%, dưới {PaymentPolicy.PartialRefundHours} tiếng không hoàn tiền. Chủ sân hủy đơn: hoàn 100%.";

        /// <summary>Phần trăm tiền được hoàn nếu khách tự hủy vào thời điểm <paramref name="nowLocal"/>.</summary>
        public static int CustomerRefundPercent(Booking booking, DateTime nowLocal) =>
            PaymentPolicy.RefundPercent((StartsAt(booking) - nowLocal).TotalHours, MinutesSincePaid(booking, VnTime.ToUtc(nowLocal)));

        /// <summary>Số phút đã trôi qua từ lúc đơn được thanh toán (null nếu chưa thanh toán).</summary>
        public static double? MinutesSincePaid(Booking booking, DateTime utcNow) =>
            booking.PaidAt.HasValue ? (utcNow - booking.PaidAt.Value).TotalMinutes : null;

        /// <summary>
        /// Doanh thu thực chủ sân giữ lại từ một đơn:
        /// đơn đã thanh toán còn hiệu lực → toàn bộ tiền; đơn hủy có hoàn tiền một phần → phần không hoàn lại;
        /// còn lại (chưa trả tiền, hoàn 100%) → 0.
        /// </summary>
        public static decimal RevenueOf(Booking b)
        {
            if (b.PaymentStatus == PaymentStatus.Paid && b.Status != BookingStatus.Cancelled) return b.TotalAmount;
            // Hủy sát giờ (dưới 6h) đơn trả bằng ví: không hoàn, chủ sân giữ toàn bộ tiền
            if (b.PaymentStatus == PaymentStatus.Paid && b.Status == BookingStatus.Cancelled) return Math.Max(0, b.TotalAmount - (b.RefundAmount ?? 0));
            if (b.PaymentStatus is PaymentStatus.RefundPending or PaymentStatus.Refunded && b.RefundAmount.HasValue)
                return Math.Max(0, b.TotalAmount - b.RefundAmount.Value);
            return 0;
        }

        /// <summary>
        /// <see cref="RevenueOf"/> viết cho SQL Server: cộng tiền ngay trong cơ sở dữ liệu, không nạp từng đơn vào bộ nhớ.
        /// Hai cách tính phải cho cùng kết quả (có test so sánh).
        /// </summary>
        public static IQueryable<BookingRevenue> SelectRevenue(this IQueryable<Booking> bookings) =>
            bookings.Select(b => new BookingRevenue
            {
                FacilityId = b.Court!.FacilityId,
                Date = b.BookingDate,
                Revenue = b.PaymentStatus == PaymentStatus.Paid && b.Status != BookingStatus.Cancelled ? b.TotalAmount
                    : b.PaymentStatus == PaymentStatus.Paid
                        || ((b.PaymentStatus == PaymentStatus.RefundPending || b.PaymentStatus == PaymentStatus.Refunded) && b.RefundAmount != null)
                        ? (b.TotalAmount > (b.RefundAmount ?? 0) ? b.TotalAmount - (b.RefundAmount ?? 0) : 0)
                        : 0
            });

        /// <summary>Số tiền hoàn theo phần trăm (làm tròn xuống tới đồng, giống <see cref="PaymentPolicy.RefundAmount"/>).</summary>
        public static decimal RefundAmountFor(decimal total, int percent) =>
            percent >= 100 ? total : Math.Floor(total * percent / 100m);

        /// <summary>Thời điểm bắt đầu trận (giờ địa phương).</summary>
        public static DateTime StartsAt(Booking booking) =>
            booking.BookingDate.ToDateTime(TimeOnly.FromTimeSpan(booking.StartTime));

        /// <summary>Thời điểm kết thúc giờ chơi (giờ địa phương). Cộng TimeSpan để không lỗi với ca kết thúc lúc 24:00.</summary>
        public static DateTime EndsAt(Booking booking) =>
            booking.BookingDate.ToDateTime(TimeOnly.MinValue) + booking.EndTime;

        /// <summary>
        /// Khách chỉ được đánh giá khi đã KẾT THÚC giờ chơi và đơn hợp lệ
        /// (đã hoàn thành, hoặc đã xác nhận + thanh toán). Đơn hủy không được đánh giá.
        /// </summary>
        public static bool CanReview(Booking booking, DateTime nowLocal) =>
            !booking.IsCounterBooking // đơn chủ sân đặt hộ tại quầy: không phải khách thật nên không được đánh giá
            && booking.Status != BookingStatus.Cancelled
            && booking.NoShowAt == null // không đến sân thì không có gì để đánh giá
            && EndsAt(booking) <= nowLocal
            && (booking.Status == BookingStatus.Completed
                || (booking.Status == BookingStatus.Confirmed && booking.PaymentStatus == PaymentStatus.Paid));

        /// <summary>
        /// Lý do KHÔNG được tạo kèo ghép đội từ đơn này; null nếu được phép.
        /// Chỉ đơn đã thanh toán, chưa hủy và chưa tới giờ bắt đầu mới tạo kèo được.
        /// </summary>
        public static string? GetMatchPostBlockReason(Booking booking, DateTime nowLocal)
        {
            if (booking.Status == BookingStatus.Cancelled)
                return "Đơn đặt sân này đã bị hủy nên không thể tạo kèo.";
            if (booking.PaymentStatus != PaymentStatus.Paid)
                return "Bạn cần thanh toán đơn đặt sân trước khi tạo kèo.";
            if (StartsAt(booking) <= nowLocal)
                return "Trận đấu của đơn này đã bắt đầu hoặc đã kết thúc nên không thể tạo kèo nữa.";
            return null;
        }

        /// <summary>
        /// Lý do khách KHÔNG được tự hủy đơn; trả về null nếu được phép hủy.
        /// (Chủ cụm sân không bị ràng buộc bởi quy tắc này.)
        /// </summary>
        public static string? GetCustomerCancelBlockReason(Booking booking, DateTime nowLocal)
        {
            if (booking.Status == BookingStatus.Cancelled)
            {
                return "Đơn đặt sân này đã được hủy trước đó.";
            }

            if (booking.Status == BookingStatus.Completed)
            {
                return "Đơn đặt sân đã hoàn thành, không thể hủy.";
            }

            if (booking.CheckedInAt != null)
            {
                return "Vé đã được soát tại sân nên không thể tự hủy. Vui lòng liên hệ chủ sân.";
            }

            var startAt = StartsAt(booking);
            if (startAt <= nowLocal)
            {
                return "Đã đến hoặc quá giờ thi đấu nên không thể tự hủy đơn. Vui lòng liên hệ chủ sân.";
            }

            // Trước giờ thi đấu khách luôn được tự hủy; hủy sát giờ chỉ bị giảm phần tiền hoàn (xem CustomerRefundPercent).
            return null;
        }

        /// <summary>
        /// Lý do nhân viên KHÔNG được hủy đơn của khách (hủy kiểu này hoàn 100%); null nếu được.
        /// Đơn của chính nhân viên đặt thì theo quy tắc khách hàng, không theo hàm này.
        /// Khách đã vào sân, hoặc đã tới giờ chơi mà đơn đã trả tiền: chỉ Chủ sân được hủy, vì tiền hoàn lấy từ ví Chủ sân.
        /// </summary>
        public static string? GetStaffCancelBlockReason(Booking booking, bool isOwner, DateTime nowLocal)
        {
            if (booking.Status == BookingStatus.Cancelled) return $"Đơn #BK-{booking.Id} đã được hủy trước đó.";
            if (booking.Status == BookingStatus.Completed) return $"Đơn #BK-{booking.Id} đã hoàn thành, không thể hủy.";
            if (isOwner) return null;
            if (booking.CheckedInAt != null)
                return $"Khách đơn #BK-{booking.Id} đã vào sân. Chỉ Chủ sân hủy được đơn này.";
            if (booking.PaymentStatus != PaymentStatus.Unpaid && StartsAt(booking) <= nowLocal)
                return $"Đơn #BK-{booking.Id} đã trả tiền và đã tới giờ chơi. Chỉ Chủ sân hủy và hoàn tiền được.";
            return null;
        }

        /// <summary>
        /// Lý do KHÔNG hoàn tiền theo khiếu nại được; null nếu được. Dành cho đơn đã chơi xong nhưng sân có lỗi
        /// (hỏng đèn, mưa ngập, giao sân trễ): đơn vẫn là Hoàn thành, chỉ trả lại một phần hoặc toàn bộ tiền, một lần.
        /// Đơn chưa kết thúc thì dùng Hủy đơn.
        /// </summary>
        public static string? GetComplaintRefundBlockReason(Booking booking, DateTime nowLocal)
        {
            if (booking.Status != BookingStatus.Completed)
                return $"Đơn #BK-{booking.Id} chưa hoàn thành. Muốn trả tiền cho đơn chưa chơi, hãy dùng Hủy đơn.";
            if (booking.PaymentStatus == PaymentStatus.Refunded) return $"Đơn #BK-{booking.Id} đã được hoàn tiền trước đó.";
            if (booking.PaymentStatus != PaymentStatus.Paid) return $"Đơn #BK-{booking.Id} chưa thu tiền nên không có gì để hoàn.";
            if (EndsAt(booking).AddDays(PaymentPolicy.ComplaintRefundDays) < nowLocal)
                return $"Đơn #BK-{booking.Id} đã kết thúc quá {PaymentPolicy.ComplaintRefundDays} ngày nên không hoàn tiền theo khiếu nại được.";
            return null;
        }

        /// <summary>Đơn sắp tới: chưa hủy, chưa hoàn thành và chưa qua giờ kết thúc.</summary>
        public static bool IsUpcoming(Booking booking, DateTime nowLocal) =>
            booking.Status is not (BookingStatus.Cancelled or BookingStatus.Completed) && EndsAt(booking) > nowLocal;

        /// <summary>Đơn đã chơi xong: đã hoàn thành, hoặc đã qua giờ kết thúc mà không bị hủy.</summary>
        public static bool IsFinished(Booking booking, DateTime nowLocal) =>
            booking.Status != BookingStatus.Cancelled && !IsUpcoming(booking, nowLocal);

        /// <summary>
        /// Tiền phải trả lại khách khi chuyển đơn sang sân có giá thấp hơn. <paramref name="courtAmount"/> là tiền sân khách đang chịu
        /// (đã trừ giảm giá, không gồm dịch vụ); <paramref name="targetListed"/> là giá niêm yết của sân mới cho cùng khung giờ.
        /// Sân mới đắt hơn hoặc chưa có bảng giá thì trả về 0: khách không phải bù thêm.
        /// </summary>
        public static decimal TransferPriceDifference(decimal courtAmount, decimal? targetListed, VipTier? memberTier)
        {
            if (targetListed is not { } listed) return 0m;
            var target = listed - (memberTier is { } tier ? MembershipPolicy.DiscountFor(tier, listed) : 0m);
            return Math.Max(0m, courtAmount - target);
        }

        /// <summary>
        /// Lỗi giá riêng khi đặt tại quầy; null nếu hợp lệ. Thu khác giá niêm yết phải ghi lý do để Chủ sân đối soát được.
        /// </summary>
        public static string? CounterPriceError(string courtName, decimal? listed, decimal charged, string? reason) =>
            listed is { } price && price != charged && string.IsNullOrWhiteSpace(reason)
                ? $"{courtName}: giá niêm yết {price:N0}đ, giá nhập {charged:N0}đ. Vui lòng ghi lý do thu khác giá niêm yết."
                : null;

        /// <summary>Lý do KHÔNG mở lại được đơn đã hủy; null nếu được (còn phải qua bước kiểm tra trùng lịch).</summary>
        public static string? GetReopenBlockReason(Booking booking, bool cancelledByCustomer, DateTime nowLocal)
        {
            if (booking.Status != BookingStatus.Cancelled) return $"Đơn #BK-{booking.Id} chưa bị hủy.";
            if (booking.PaymentStatus == PaymentStatus.Refunded)
                return $"Đơn #BK-{booking.Id} đã hoàn tiền cho khách nên không thể mở lại. Vui lòng tạo đơn mới bằng Đặt tại quầy.";
            if (booking.NoShowAt != null)
                return $"Đơn #BK-{booking.Id} bị hủy vì khách không đến. Hãy dùng Bỏ ghi nhận không đến.";
            if (EndsAt(booking) <= nowLocal)
                return $"Đơn #BK-{booking.Id} đã qua giờ chơi nên không thể mở lại.";
            if (cancelledByCustomer)
                return $"Khách đã tự hủy đơn #BK-{booking.Id} nên không thể mở lại. Khách đổi ý thì đặt lại, hoặc tạo đơn mới bằng Đặt tại quầy.";
            return null;
        }

        // ================== ĐẶT ONLINE / CHUYỂN TRẠNG THÁI / SOÁT VÉ ==================

        /// <summary>
        /// Lỗi khung giờ khi khách đặt online; null nếu hợp lệ.
        /// - Phải bắt đầu và kết thúc đúng mép các ô trên lịch (không đặt 18:30–18:31 để khóa cả ô 18:00).
        /// - Ô đã bắt đầu thì không nhận nữa: khách trả đủ tiền mà chỉ chơi được phần còn lại, lại không tự hủy được.
        /// Đơn tại quầy không áp dụng (nhân viên được đặt giờ lẻ và cho khách vào giữa ca).
        /// </summary>
        public static string? OnlineSlotError(Facility facility, DateOnly date, TimeSpan start, TimeSpan end, DateTime nowLocal)
        {
            var blocks = HourBlocks(facility);
            if (!blocks.Any(b => b.Start == start) || !blocks.Any(b => b.End == end))
                return "Khung giờ phải trùng với các ô giờ trên lịch sân. Vui lòng chọn lại trên lịch.";
            return IsSlotStarted(date, start, nowLocal)
                ? $"Khung giờ bắt đầu lúc {Hm(start)} đã bắt đầu. Vui lòng chọn khung giờ sau."
                : null;
        }

        /// <summary>Ô giờ đã bắt đầu (khách online không đặt được nữa).</summary>
        public static bool IsSlotStarted(DateOnly date, TimeSpan start, DateTime nowLocal) => At(date, start) <= nowLocal;

        /// <summary>
        /// Các bước chuyển trạng thái hợp lệ của đơn. Hoàn thành là trạng thái cuối;
        /// đơn đã hủy chỉ mở lại được về Đã xác nhận (và phải qua bước kiểm tra trùng lịch).
        /// </summary>
        private static readonly Dictionary<BookingStatus, BookingStatus[]> AllowedNextStatus = new()
        {
            [BookingStatus.Pending] = new[] { BookingStatus.Confirmed, BookingStatus.Cancelled },
            [BookingStatus.Confirmed] = new[] { BookingStatus.Completed, BookingStatus.Cancelled },
            [BookingStatus.Cancelled] = new[] { BookingStatus.Confirmed },
            [BookingStatus.Completed] = Array.Empty<BookingStatus>(),
        };

        public static bool CanChangeStatus(BookingStatus from, BookingStatus to) =>
            Enum.IsDefined(to) && (from == to || (AllowedNextStatus.TryGetValue(from, out var next) && next.Contains(to)));

        /// <summary>Tên trạng thái đơn bằng tiếng Việt.</summary>
        public static string StatusText(BookingStatus status) => status switch
        {
            BookingStatus.Pending => "Chờ xác nhận",
            BookingStatus.Confirmed => "Đã xác nhận",
            BookingStatus.Completed => "Đã hoàn thành",
            BookingStatus.Cancelled => "Đã hủy",
            _ => "Không xác định"
        };

        /// <summary>Khách được vào sân sớm nhất ngần này phút trước giờ chơi nếu ca bắt đầu ngay sau nửa đêm (ngày chơi là hôm sau).</summary>
        public const int EarlyCheckInMinutes = 60;

        /// <summary>
        /// Lý do KHÔNG được soát vé; null nếu được. Chỉ soát trong đúng ngày chơi:
        /// soát trước nhiều ngày thì vé mất tác dụng chống dùng lại.
        /// </summary>
        public static string? GetCheckInBlockReason(Booking booking, DateTime nowLocal)
        {
            if (booking.Status == BookingStatus.Cancelled)
                return $"Vé #BK-{booking.Id} đã bị hủy, không thể check-in.";
            if (booking.CheckedInAt != null)
                return $"Vé #BK-{booking.Id} đã check-in lúc {VnTime.FromUtc(booking.CheckedInAt.Value):HH:mm dd/MM}.";
            var today = DateOnly.FromDateTime(nowLocal);
            if (booking.BookingDate < today)
                return $"Vé #BK-{booking.Id} của ngày {booking.BookingDate:dd/MM/yyyy} đã qua, không thể check-in.";
            if (booking.BookingDate > today && StartsAt(booking) - nowLocal > TimeSpan.FromMinutes(EarlyCheckInMinutes))
                return $"Vé #BK-{booking.Id} của ngày {booking.BookingDate:dd/MM/yyyy}, chưa tới ngày chơi nên chưa check-in được.";
            if (IsHoldExpired(booking, VnTime.ToUtc(nowLocal)))
                return $"Đơn #BK-{booking.Id} chưa thanh toán và đã quá {HoldMinutes} phút giữ chỗ, sân đã mở cho người khác. Hãy tạo đơn mới bằng Đặt tại quầy.";
            return null;
        }

        /// <summary>Chờ khách thêm ngần này phút sau giờ bắt đầu rồi mới được ghi nhận "không đến".</summary>
        public const int NoShowWaitMinutes = 15;

        /// <summary>Lý do KHÔNG được ghi nhận "khách không đến"; null nếu được.</summary>
        public static string? GetNoShowBlockReason(Booking booking, DateTime nowLocal)
        {
            if (booking.NoShowAt != null) return $"Đơn #BK-{booking.Id} đã được ghi nhận khách không đến.";
            if (booking.CheckedInAt != null) return $"Đơn #BK-{booking.Id} đã soát vé, khách đã vào sân.";
            if (booking.Status is not (BookingStatus.Confirmed or BookingStatus.Completed))
                return $"Đơn #BK-{booking.Id} đang ở trạng thái {StatusText(booking.Status).ToLower()} nên không ghi nhận được.";
            if (booking.PaymentStatus is not (PaymentStatus.Paid or PaymentStatus.Unpaid))
                return $"Đơn #BK-{booking.Id} đang chờ xử lý thanh toán. Hãy xử lý thanh toán trước.";
            if (StartsAt(booking).AddMinutes(NoShowWaitMinutes) > nowLocal)
                return $"Chỉ ghi nhận khách không đến sau giờ bắt đầu {NoShowWaitMinutes} phút.";
            return null;
        }

        /// <summary>Lý do KHÔNG bỏ được ghi nhận "khách không đến"; null nếu được.</summary>
        public static string? GetUndoNoShowBlockReason(Booking booking) =>
            booking.NoShowAt == null ? $"Đơn #BK-{booking.Id} không có ghi nhận khách không đến."
            : booking.PaymentStatus is not (PaymentStatus.Paid or PaymentStatus.Unpaid)
                ? $"Đơn #BK-{booking.Id} đang chờ xử lý hoàn tiền nên không bỏ ghi nhận được."
            : null;

        /// <summary>Số lượng tối đa của 1 dịch vụ trong 1 lần đặt.</summary>
        public const int MaxServiceQuantity = 50;

        /// <summary>Số lượng hợp lệ của một dịch vụ khách chọn (không gửi = 1, giới hạn 1..<see cref="MaxServiceQuantity"/>).</summary>
        public static int ServiceQuantity(IReadOnlyDictionary<int, int>? quantities, int serviceId) =>
            quantities != null && quantities.TryGetValue(serviceId, out var q) ? Math.Clamp(q, 1, MaxServiceQuantity) : 1;

        /// <summary>
        /// Số giây còn lại để thanh toán online: hết hạn giữ chỗ hoặc tới giờ chơi, tùy mốc nào đến trước (0 nếu đã hết).
        /// </summary>
        public static int HoldRemainingSeconds(Booking booking, DateTime utcNow)
        {
            var remaining = TimeSpan.FromMinutes(HoldMinutes) - (utcNow - booking.CreatedAt);
            var untilStart = StartsAt(booking) - VnTime.FromUtc(utcNow);
            return Math.Max(0, (int)Math.Min(remaining.TotalSeconds, untilStart.TotalSeconds));
        }

        /// <summary>Ngày chơi nói theo hôm nay, dùng trong lời nhắc: "hôm nay", "ngày mai (13/12)" hoặc "ngày 20/12".</summary>
        public static string DayText(DateOnly date, DateTime nowLocal)
        {
            var today = DateOnly.FromDateTime(nowLocal);
            return date == today ? "hôm nay" : date == today.AddDays(1) ? $"ngày mai ({date:dd/MM})" : $"ngày {date:dd/MM}";
        }

        /// <summary>Tên, số điện thoại, ghi chú quá dài so với cột trong database; null nếu hợp lệ.</summary>
        public static string? ContactError(string? name, string? phone, string? note) =>
            name?.Length > 100 ? "Họ tên người đặt tối đa 100 ký tự."
            : phone?.Length > 20 ? "Số điện thoại tối đa 20 ký tự."
            : note?.Length > 500 ? "Ghi chú tối đa 500 ký tự."
            : null;

        /// <summary>
        /// Chia [start, end) thành các đoạn liền nhau, mỗi đoạn kèm khung giá đang áp dụng (null nếu chưa có khung nào phủ).
        /// Nhiều khung cùng phủ một đoạn thì khung thêm sau cùng (Id lớn nhất) được ưu tiên, không cộng dồn.
        /// </summary>
        private static IEnumerable<(TimeSpan Start, TimeSpan End, TimeSlot? Slot)> PriceSegments(IEnumerable<TimeSlot> timeSlots, TimeSpan start, TimeSpan end)
        {
            if (end <= start) yield break;
            var slots = timeSlots.Where(s => s.StartTime < end && s.EndTime > start).ToList();

            // Các mốc chia đoạn: điểm đầu/cuối của đơn + các điểm đầu/cuối khung giá nằm bên trong
            var points = new SortedSet<TimeSpan> { start, end };
            foreach (var s in slots)
            {
                if (s.StartTime > start && s.StartTime < end) points.Add(s.StartTime);
                if (s.EndTime > start && s.EndTime < end) points.Add(s.EndTime);
            }

            TimeSpan? previous = null;
            foreach (var point in points)
            {
                if (previous.HasValue)
                {
                    var segStart = previous.Value;
                    var covering = slots
                        .Where(s => s.StartTime <= segStart && s.EndTime >= point)
                        .OrderByDescending(s => s.Id)
                        .FirstOrDefault();
                    yield return (segStart, point, covering);
                }
                previous = point;
            }
        }

        /// <summary>
        /// Tính tiền sân cho khoảng [start, end) theo bảng giá khung giờ (đơn giá tính theo giờ, lẻ phút tính theo tỷ lệ).
        /// Trả về null nếu có đoạn chưa được chủ sân đặt giá: hệ thống KHÔNG tự áp một mức giá mặc định
        /// (khách không thấy trước, chủ sân không biết mình đang bán giá đó) mà chặn đặt khung giờ đó.
        /// </summary>
        public static decimal? CalculatePrice(IEnumerable<TimeSlot> timeSlots, TimeSpan start, TimeSpan end)
        {
            if (end <= start) return 0m;
            decimal total = 0m;
            foreach (var (segStart, segEnd, slot) in PriceSegments(timeSlots, start, end))
            {
                if (slot == null) return null;
                total += (decimal)(segEnd - segStart).TotalHours * slot.Price;
            }
            return Math.Round(total, 0, MidpointRounding.AwayFromZero);
        }

        /// <summary>Các đoạn trong [start, end) chưa có khung giá (đã gộp các đoạn liền nhau).</summary>
        public static List<(TimeSpan Start, TimeSpan End)> UnpricedSegments(IEnumerable<TimeSlot> timeSlots, TimeSpan start, TimeSpan end)
        {
            var result = new List<(TimeSpan Start, TimeSpan End)>();
            foreach (var (segStart, segEnd, slot) in PriceSegments(timeSlots, start, end))
            {
                if (slot != null) continue;
                if (result.Count > 0 && result[^1].End == segStart) result[^1] = (result[^1].Start, segEnd);
                else result.Add((segStart, segEnd));
            }
            return result;
        }

        /// <summary>Các khoảng trong giờ mở cửa của cụm sân mà sân con chưa có giá (khách không đặt được các khoảng này).</summary>
        public static List<(TimeSpan Start, TimeSpan End)> UnpricedOpenHours(Facility facility, IEnumerable<TimeSlot> timeSlots)
        {
            var slots = timeSlots.ToList();
            return OpenSegments(facility).SelectMany(seg => UnpricedSegments(slots, seg.Start, seg.End)).ToList();
        }

        /// <summary>Chuỗi "05:30–06:00, 22:00–22:30" cho danh sách khoảng giờ.</summary>
        public static string RangesText(IEnumerable<(TimeSpan Start, TimeSpan End)> ranges) =>
            string.Join(", ", ranges.Select(r => $"{Hm(r.Start)}–{Hm(r.End)}"));

        /// <summary>Lỗi khi khoảng giờ đặt có đoạn chưa có giá; null nếu đã có giá đầy đủ.</summary>
        public static string? UnpricedError(string courtName, IEnumerable<TimeSlot> timeSlots, TimeSpan start, TimeSpan end)
        {
            var gaps = UnpricedSegments(timeSlots, start, end);
            return gaps.Count == 0 ? null
                : $"{courtName} chưa có bảng giá cho khung {RangesText(gaps)} nên chưa nhận đặt khung giờ này. Vui lòng chọn giờ khác hoặc liên hệ chủ sân.";
        }

        // ================== BẢO TRÌ SÂN & ĐẶT NHIỀU SÂN ==================

        /// <summary>Mốc thời gian (giờ địa phương) của 1 giờ trong ngày đặt sân. Cộng TimeSpan để mốc 24:00 thành 00:00 hôm sau.</summary>
        public static DateTime At(DateOnly date, TimeSpan time) => date.ToDateTime(TimeOnly.MinValue) + time;

        /// <summary>Khoảng [start, end) của ngày <paramref name="date"/> có trùng lịch bảo trì không.</summary>
        public static bool OverlapsMaintenance(CourtMaintenance m, DateOnly date, TimeSpan start, TimeSpan end)
            => m.StartAt < At(date, end) && m.EndAt > At(date, start);

        /// <summary>Lịch bảo trì đầu tiên trùng khoảng giờ (null nếu không trùng).</summary>
        public static CourtMaintenance? FindMaintenance(IEnumerable<CourtMaintenance> maintenances, DateOnly date, TimeSpan start, TimeSpan end)
            => maintenances.FirstOrDefault(m => OverlapsMaintenance(m, date, start, end));

        /// <summary>
        /// Số "lượt giữ chỗ" đang mở của 1 khách: các đơn cùng mã nhóm (đặt nhiều sân 1 lần) chỉ tính là 1 lượt.
        /// </summary>
        public static int CountHoldGroups(IEnumerable<(int Id, string? GroupCode)> holds)
            => holds.Select(h => string.IsNullOrEmpty(h.GroupCode) ? "#" + h.Id : h.GroupCode).Distinct().Count();

        /// <summary>Mã nhóm cho các đơn đặt cùng lúc nhiều sân con, vd "G7K2P9QX".</summary>
        public static string NewGroupCode() => "G" + TicketCode.New()[..7];

        /// <summary>Chuỗi mô tả khoảng bảo trì, vd "07/12 08:00 – 07/12 12:00".</summary>
        public static string MaintenanceText(CourtMaintenance m)
            => m.StartAt.Date == m.EndAt.Date || (m.EndAt == m.StartAt.Date.AddDays(1))
                ? $"{m.StartAt:dd/MM} {m.StartAt:HH\\:mm} – {(m.EndAt == m.StartAt.Date.AddDays(1) ? "24:00" : m.EndAt.ToString("HH\\:mm"))}"
                : $"{m.StartAt:dd/MM HH\\:mm} – {m.EndAt:dd/MM HH\\:mm}";

        // ================== GIỜ HOẠT ĐỘNG (hỗ trợ mở qua nửa đêm) ==================

        /// <summary>Mốc 24:00 — kết thúc ngày.</summary>
        public static readonly TimeSpan EndOfDay = TimeSpan.FromDays(1);

        /// <summary>
        /// Các đoạn giờ hoạt động trong MỘT ngày lịch của cụm sân.
        /// - Bình thường (06:00 → 23:00): một đoạn [06:00, 23:00).
        /// - Mở qua đêm (16:00 → 02:00): hai đoạn [00:00, 02:00) (phần kéo dài của đêm hôm trước) và [16:00, 24:00).
        /// - Đóng cửa lúc 00:00 (16:00 → 00:00): một đoạn [16:00, 24:00).
        /// Đơn đặt sân không vắt qua nửa đêm: khung 23:00–01:00 được đặt thành 2 đơn của 2 ngày.
        /// </summary>
        public static List<(TimeSpan Start, TimeSpan End)> OpenSegments(TimeSpan opening, TimeSpan closing)
        {
            var segments = new List<(TimeSpan, TimeSpan)>();
            if (closing >= EndOfDay) closing = EndOfDay;
            if (closing > opening)
            {
                segments.Add((opening, closing));
            }
            else
            {
                if (closing > TimeSpan.Zero) segments.Add((TimeSpan.Zero, closing));
                segments.Add((opening, EndOfDay));
            }
            return segments;
        }

        public static List<(TimeSpan Start, TimeSpan End)> OpenSegments(Facility facility)
            => OpenSegments(facility.OpeningTime, facility.ClosingTime);

        /// <summary>Khoảng [start, end) có nằm trọn trong một đoạn giờ hoạt động không.</summary>
        public static bool IsWithinOpenHours(Facility facility, TimeSpan start, TimeSpan end)
            => end > start && OpenSegments(facility).Any(s => start >= s.Start && end <= s.End);

        /// <summary>Các block 1 tiếng trong ngày theo giờ hoạt động (block cuối mỗi đoạn có thể ngắn hơn 1 tiếng).</summary>
        public static List<(TimeSpan Start, TimeSpan End)> HourBlocks(Facility facility)
        {
            var blocks = new List<(TimeSpan, TimeSpan)>();
            foreach (var (segStart, segEnd) in OpenSegments(facility))
            {
                for (var t = segStart; t < segEnd; t = t.Add(TimeSpan.FromHours(1)))
                {
                    var e = t.Add(TimeSpan.FromHours(1));
                    blocks.Add((t, e > segEnd ? segEnd : e));
                }
            }
            return blocks;
        }


        /// <summary>Đọc giờ dạng "HH:mm", chấp nhận "24:00" (nửa đêm cuối ngày).</summary>
        public static bool TryParseHm(string? s, out TimeSpan value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            if (s == "24:00" || s == "24:00:00") { value = EndOfDay; return true; }
            return TimeSpan.TryParse(s, out value) && value >= TimeSpan.Zero && value < EndOfDay;
        }
        /// <summary>Định dạng giờ, hiển thị mốc 24:00 thay vì 1.00:00.</summary>
        public static string Hm(TimeSpan t) => t >= EndOfDay ? "24:00" : t.ToString(@"hh\:mm");

        /// <summary>Chuỗi giờ mở cửa, vd "06:00 – 23:00" hoặc "16:00 – 02:00 (hôm sau)".</summary>
        public static string OpenHoursText(Facility facility)
            => $"{Hm(facility.OpeningTime)} – {Hm(facility.ClosingTime)}{(facility.IsOvernight && facility.ClosingTime > TimeSpan.Zero ? " (hôm sau)" : "")}";

        // ================== HIỂN THỊ TRẠNG THÁI ĐƠN ==================

        /// <summary>Nhãn trạng thái dùng chung cho mọi màn hình: (lớp badge-soft, icon, chữ).</summary>
        public static (string Tone, string Icon, string Text) StatusBadge(Booking b)
        {
            if (b.NoShowAt != null)
                return ("danger", "bi-person-x", b.PaymentStatus == PaymentStatus.Paid ? "Khách không đến · Đã thu tiền" : "Khách không đến");
            if (b.Status == BookingStatus.Cancelled)
            {
                return b.PaymentStatus switch
                {
                    PaymentStatus.RefundPending => ("warning", "bi-arrow-counterclockwise", "Đã hủy · Chờ hoàn tiền"),
                    PaymentStatus.Refunded => ("neutral", "bi-check2-circle", "Đã hủy · Đã hoàn tiền"),
                    _ => ("danger", "bi-x-circle", "Đã hủy")
                };
            }
            if (b.Status == BookingStatus.Completed)
                return b.PaymentStatus switch
                {
                    PaymentStatus.Unpaid => ("warning", "bi-cash-coin", "Đã chơi · Chưa thu tiền"),
                    PaymentStatus.Refunded => ("neutral", "bi-arrow-counterclockwise", $"Đã chơi · Hoàn {b.RefundAmount:N0}đ"),
                    _ => ("info", "bi-flag", "Đã hoàn thành")
                };
            return b.PaymentStatus switch
            {
                PaymentStatus.Paid => ("success", "bi-check-circle", "Đã thanh toán"),
                _ => b.Status == BookingStatus.Confirmed
                    ? ("accent", "bi-cash-coin", "Đã giữ chỗ · Trả tại sân")
                    : ("warning", "bi-hourglass-split", "Chờ thanh toán")
            };
        }
    }
}
