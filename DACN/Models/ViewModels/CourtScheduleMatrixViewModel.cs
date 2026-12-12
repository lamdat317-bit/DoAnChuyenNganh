using System;
using System.Collections.Generic;
using DACN.Models.DTOs;
using DACN.Services;

namespace DACN.Models.ViewModels
{
    public class CourtScheduleMatrixViewModel
    {
        public int FacilityId { get; set; }
        public string FacilityName { get; set; } = string.Empty;
        public string FacilityAddress { get; set; } = string.Empty;
        public int CourtId { get; set; }
        public string CourtName { get; set; } = string.Empty;
        public string SportTypeName { get; set; } = string.Empty;
        public DateOnly SelectedDate { get; set; }
        public List<TimeSlotMatrixDto> Slots { get; set; } = new List<TimeSlotMatrixDto>();
        public List<Court> OtherCourtsInFacility { get; set; } = new List<Court>();
        public List<FacilityService> AvailableServices { get; set; } = new List<FacilityService>();

        /// <summary>Lịch trống của TẤT CẢ sân con đang hoạt động trong cụm (sân đang xem đứng đầu) để khách chọn nhiều sân 1 lần.</summary>
        public List<CourtMatrixRow> Courts { get; set; } = new List<CourtMatrixRow>();
    }

    /// <summary>Một hàng trong bảng chọn sân: 1 sân con và các khung giờ trong ngày.</summary>
    public class CourtMatrixRow
    {
        public int CourtId { get; set; }
        public string CourtName { get; set; } = string.Empty;
        public List<TimeSlotMatrixDto> Slots { get; set; } = new List<TimeSlotMatrixDto>();
        public int AvailableCount => Slots.Count(s => s.Availability == SlotAvailability.Available);

        /// <summary>Các sân con dùng chung mặt sân với sân này (không đặt cùng giờ được).</summary>
        public List<(int Id, string Name)> SharedCourts { get; set; } = new();
    }

    public class FacilityTimelineScheduleViewModel
    {
        public Facility Facility { get; set; } = null!;
        public DateOnly SelectedDate { get; set; }
        public List<TimeSpan> TimelineHours { get; set; } = new List<TimeSpan>();
        public Dictionary<int, List<Booking>> CourtBookings { get; set; } = new Dictionary<int, List<Booking>>();

        /// <summary>Lịch bảo trì có giao với ngày đang xem của từng sân con (gồm cả sân dùng chung mặt sân).</summary>
        public Dictionary<int, List<CourtMaintenance>> CourtMaintenances { get; set; } = new Dictionary<int, List<CourtMaintenance>>();

        /// <summary>Các sân con dùng chung mặt sân: đơn của sân này khóa giờ của sân kia.</summary>
        public SharedCourtMap SharedCourts { get; set; } = SharedCourtMap.Empty;
    }
}
