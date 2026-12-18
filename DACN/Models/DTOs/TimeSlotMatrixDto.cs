using System;
using DACN.Models.Enums;

namespace DACN.Models.DTOs
{
    public enum SlotAvailability
    {
        Available,
        Booked,
        PendingPayment,
        PastTime,
        /// <summary>Sân đang có lịch bảo trì trong khung giờ này.</summary>
        Maintenance,
        /// <summary>Chủ sân chưa đặt giá cho khung giờ này nên chưa nhận đặt.</summary>
        Unpriced
    }

    public class TimeSlotMatrixDto
    {
        public int SlotIndex { get; set; }
        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }
        public string TimeLabel => $"{StartTime:hh\\:mm} - {EndTime:hh\\:mm}";
        public decimal Price { get; set; }
        public bool IsPeakHour { get; set; }
        public SlotAvailability Availability { get; set; } = SlotAvailability.Available;
        public int? BookingId { get; set; }
        public string? BookedByCustomerName { get; set; }
        public BookingStatus? BookingStatus { get; set; }
        public string? MaintenanceReason { get; set; }

        /// <summary>Ô bị khóa vì sân khác dùng chung mặt sân có đơn: tên sân đó (null nếu đơn ở chính sân này).</summary>
        public string? SharedCourtName { get; set; }
    }
}
