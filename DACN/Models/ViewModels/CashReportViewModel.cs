using System;
using System.Collections.Generic;
using System.Linq;

namespace DACN.Models.ViewModels
{
    /// <summary>Tiền mặt thu tại quầy trong một ngày (BookingLog.Amount: dương là thu, âm là trả lại chênh lệch cho khách).</summary>
    public class CashReportViewModel
    {
        public DateOnly Date { get; set; }
        public int? SelectedFacilityId { get; set; }
        public List<Facility> Facilities { get; set; } = new();
        public List<BookingLog> Entries { get; set; } = new();

        public decimal Total => Entries.Sum(e => e.Amount ?? 0);

        public IEnumerable<(string Name, int Count, decimal Total)> ByStaff => Entries
            .GroupBy(e => e.ActorId ?? e.ActorName)
            .Select(g => (g.Last().ActorName, g.Count(), g.Sum(e => e.Amount ?? 0)))
            .OrderByDescending(x => x.Item3);
    }
}
