using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.DTOs;
using DACN.Models.Enums;
using DACN.Models.ViewModels;

namespace DACN.Services
{
    public interface IBookingService
    {
        /// <summary>
        /// Tạo đơn đặt sân với cơ chế bảo vệ Race Condition & Double Booking bằng Serializable Transaction.
        /// </summary>
        Task<BookingResult> CreateBookingAsync(BookingDto dto);

        /// <summary>
        /// Chủ sân đặt sân nhanh tại quầy (đơn được xác nhận ngay, có thể đã/chưa thu tiền).
        /// Dùng chung cơ chế chống trùng lịch với khách đặt online.
        /// </summary>
        Task<BookingResult> CreateCounterBookingAsync(BookingDto dto, decimal? totalAmountOverride, bool isPaid);

        /// <summary>
        /// Khách đặt nhiều sân con của cùng 1 cụm sân trong 1 lần (tất cả hoặc không đơn nào).
        /// Các đơn dùng chung mã nhóm để giữ chỗ và thanh toán 1 lần.
        /// </summary>
        Task<BookingResult> CreateGroupBookingAsync(List<BookingDto> items);

        /// <summary>Chủ sân đặt tại quầy nhiều sân con cùng lúc (giá riêng, nếu có, tính cho mỗi sân).</summary>
        Task<BookingResult> CreateCounterGroupBookingAsync(List<BookingDto> items, decimal? pricePerCourtOverride, bool isPaid);

        /// <summary>
        /// Lấy ma trận khung giờ còn trống / đã đặt của 1 sân con trong ngày được chọn (dành cho Customer).
        /// </summary>
        Task<CourtScheduleMatrixViewModel> GetCourtScheduleMatrixAsync(int courtId, DateOnly date);

        /// <summary>
        /// Lấy bảng biểu thời gian (Timeline Schedule Board) của toàn bộ các sân trong cụm (dành cho Owner/Admin).
        /// </summary>
        Task<FacilityTimelineScheduleViewModel> GetFacilityTimelineScheduleAsync(int facilityId, DateOnly date);

        /// <summary>
        /// Kiểm tra đơn còn được phép thanh toán hay không (tự hủy nếu đã quá hạn giữ chỗ).
        /// Khi thất bại, <see cref="BookingResult.Booking"/> vẫn được gán (nếu đơn tồn tại) để controller điều hướng phù hợp.
        /// </summary>
        Task<BookingResult> CheckPayableAsync(int bookingId);

        /// <summary>Chủ sân xác nhận / từ chối biên lai chuyển khoản (đơn cũ trả bằng chuyển khoản, trước khi có ví).</summary>
        Task<BookingResult> VerifyPaymentAsync(int bookingId, bool approve, string? reason);

        /// <summary>Chủ sân xác nhận đã hoàn tiền cho đơn bị hủy.</summary>
        Task<BookingResult> MarkRefundedAsync(int bookingId, string? note);

        // Hủy đơn + hoàn tiền vào ví: xem IPaymentService.CancelBookingAsync

        /// <summary>
        /// Cập nhật trạng thái đơn đặt sân (dành cho Chủ sân duyệt / xác nhận thanh toán tiền mặt).
        /// </summary>
        Task<BookingResult> UpdateBookingStatusAsync(int bookingId, BookingStatus status, PaymentStatus? paymentStatus = null);

        /// <summary>
        /// Hủy toàn bộ đơn giữ chỗ đã quá hạn mà chưa thanh toán. Trả về số đơn bị hủy.
        /// </summary>
        Task<int> ReleaseExpiredHoldsAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Lấy danh sách đơn đặt sân của khách hàng.
        /// </summary>
        Task<List<Booking>> GetCustomerBookingsAsync(string customerId);

        /// <summary>
        /// Chi tiết đơn đặt sân.
        /// </summary>
        Task<Booking?> GetBookingByIdAsync(int bookingId);
    }
}
