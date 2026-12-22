using System;

namespace DACN.Models.DTOs
{
    /// <summary>Doanh thu của một đơn, tính trong SQL (xem BookingRules.SelectRevenue).</summary>
    public class BookingRevenue
    {
        public int FacilityId { get; set; }
        public DateOnly Date { get; set; }
        public decimal Revenue { get; set; }
    }
}
