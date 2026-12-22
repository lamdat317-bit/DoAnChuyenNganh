using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.DTOs;
using DACN.Models.Enums;
using DACN.Models.ViewModels;
using DACN.Repositories;
using DACN.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace DACN.Areas.Owner.Controllers
{
    /// <summary>Tiền: thống kê doanh thu, tiền mặt thu trong ngày, hoàn tiền. Chỉ Chủ sân.</summary>
    [Authorize(Roles = AppRoles.Owner)]
    public class FinanceController : FacilityAreaController
    {
        private readonly IBookingService _bookingService;

        public FinanceController(IUnitOfWork unitOfWork, INotificationService notifications, IBookingService bookingService)
            : base(unitOfWork, notifications)
        {
            _bookingService = bookingService;
        }

        // 8b. Thống kê doanh thu (biểu đồ theo ngày / tháng / sân con / khung giờ) — chỉ Chủ sân
        [HttpGet]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> Statistics(int? facilityId, int range = 30)
        {
            if (range is not (7 or 30 or 90 or 365)) range = 30;

            var facilities = await ManagedFacilities().OrderBy(f => f.Name).ToListAsync();
            var facilityIds = facilities.Select(f => f.Id).ToList();
            if (facilityId.HasValue && facilityId.Value > 0)
            {
                if (!facilityIds.Contains(facilityId.Value)) return DenyAccess();
                facilityIds = new List<int> { facilityId.Value };
            }

            var today = DateOnly.FromDateTime(VnTime.Today);
            var from = today.AddDays(-(range - 1));
            var prevFrom = from.AddDays(-range);
            var yearFrom = new DateOnly(today.Year, today.Month, 1).AddMonths(-11);
            var earliest = prevFrom < yearFrom ? prevFrom : yearFrom;

            var bookings = await _unitOfWork.Bookings.Query()
                .Include(b => b.Court)
                .Include(b => b.Customer)
                .Where(b => b.Court != null && facilityIds.Contains(b.Court.FacilityId) && b.BookingDate >= earliest && b.BookingDate <= today)
                .ToListAsync();

            static bool IsRevenue(Booking b) => BookingRules.RevenueOf(b) > 0;

            var inRange = bookings.Where(b => b.BookingDate >= from).ToList();
            var revenueInRange = inRange.Where(IsRevenue).ToList();

            var vm = new RevenueStatisticsViewModel
            {
                SelectedFacilityId = facilityId,
                RangeDays = range,
                Facilities = facilities,
                TotalRevenue = revenueInRange.Sum(BookingRules.RevenueOf),
                PreviousRevenue = bookings.Where(b => b.BookingDate >= prevFrom && b.BookingDate < from).Where(IsRevenue).Sum(BookingRules.RevenueOf),
                TotalBookings = inRange.Count,
                PaidBookings = revenueInRange.Count,
                CancelledBookings = inRange.Count(b => b.Status == BookingStatus.Cancelled),
                PendingAmount = inRange.Where(b => b.Status != BookingStatus.Cancelled && b.PaymentStatus == PaymentStatus.Unpaid).Sum(b => b.TotalAmount)
            };
            vm.AverageBookingValue = vm.PaidBookings > 0 ? vm.TotalRevenue / vm.PaidBookings : 0;
            vm.CancellationRate = vm.TotalBookings > 0 ? (double)vm.CancelledBookings / vm.TotalBookings * 100 : 0;

            // Doanh thu theo ngày (với 365 ngày thì gom theo tuần cho dễ nhìn)
            if (range <= 90)
            {
                for (var d = from; d <= today; d = d.AddDays(1))
                {
                    var day = revenueInRange.Where(b => b.BookingDate == d).ToList();
                    vm.DailyRevenue.Add(new ChartPoint { Label = d.ToString("dd/MM"), Value = day.Sum(BookingRules.RevenueOf), Count = day.Count });
                }
            }
            else
            {
                for (var d = from; d <= today; d = d.AddDays(7))
                {
                    var end = d.AddDays(7);
                    var week = revenueInRange.Where(b => b.BookingDate >= d && b.BookingDate < end).ToList();
                    vm.DailyRevenue.Add(new ChartPoint { Label = d.ToString("dd/MM"), Value = week.Sum(BookingRules.RevenueOf), Count = week.Count });
                }
            }

            // Doanh thu 12 tháng gần nhất
            for (int i = 0; i < 12; i++)
            {
                var m = yearFrom.AddMonths(i);
                var month = bookings.Where(b => b.BookingDate.Year == m.Year && b.BookingDate.Month == m.Month).Where(IsRevenue).ToList();
                vm.MonthlyRevenue.Add(new ChartPoint { Label = m.ToString("MM/yyyy"), Value = month.Sum(BookingRules.RevenueOf), Count = month.Count });
            }

            // Đang xem nhiều cụm sân: ghi kèm tên cụm để phân biệt các sân trùng tên
            var facilityNames = facilities.ToDictionary(f => f.Id, f => f.Name);
            string CourtLabel(Court c) => facilityIds.Count > 1 && facilityNames.TryGetValue(c.FacilityId, out var fn) ? $"{c.Name} · {fn}" : c.Name;
            vm.RevenueByCourt = revenueInRange
                .GroupBy(b => b.CourtId) // theo Id: nhiều cụm sân cùng có "Sân 1" thì không cộng chung
                .Select(g => new ChartPoint { Label = CourtLabel(g.First().Court!), Value = g.Sum(BookingRules.RevenueOf), Count = g.Count() })
                .OrderByDescending(p => p.Value)
                .ToList();

            vm.BookingsByHour = inRange
                .Where(b => b.Status != BookingStatus.Cancelled)
                .GroupBy(b => b.StartTime.Hours)
                .OrderBy(g => g.Key)
                .Select(g => new ChartPoint { Label = $"{g.Key:00}h", Count = g.Count(), Value = g.Sum(b => b.TotalAmount) })
                .ToList();

            vm.TopCustomers = revenueInRange
                // Đơn tại quầy không có SĐT ghi dưới tài khoản nhân viên: không phải một khách thật
                .Where(b => !b.IsCounterBooking || !string.IsNullOrWhiteSpace(b.CustomerPhone))
                .GroupBy(b => string.IsNullOrWhiteSpace(b.CustomerPhone) ? b.CustomerId : b.CustomerPhone)
                .Select(g => new TopCustomerDto
                {
                    Name = g.First().CustomerName ?? g.First().Customer?.FullName ?? "Khách hàng",
                    Phone = g.First().CustomerPhone,
                    Bookings = g.Count(),
                    Spent = g.Sum(BookingRules.RevenueOf)
                })
                .OrderByDescending(c => c.Spent)
                .Take(5)
                .ToList();

            return View(vm);
        }

        // 13. Danh sách đơn bị hủy cần hoàn tiền / đã hoàn tiền — chỉ Chủ sân
        [HttpGet]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> Refunds(int? facilityId, bool done = false)
        {
            var facilities = await ManagedFacilities().ToListAsync();
            var ids = facilities.Select(f => f.Id).ToList();
            if (facilityId.HasValue && facilityId > 0 && ids.Contains(facilityId.Value)) ids = new List<int> { facilityId.Value };

            var targetStatus = done ? PaymentStatus.Refunded : PaymentStatus.RefundPending;
            var bookings = await _unitOfWork.Bookings.Query()
                .Include(b => b.Customer)
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .Where(b => b.Court != null && ids.Contains(b.Court.FacilityId) && b.PaymentStatus == targetStatus)
                .OrderByDescending(b => done ? b.RefundedAt : b.CancelledAt)
                .Take(200)
                .ToListAsync();

            ViewBag.Facilities = facilities;
            ViewBag.SelectedFacilityId = facilityId;
            ViewBag.Done = done;
            // Đơn đã trả bằng ví: bấm hoàn là chuyển tiền thật từ ví Chủ sân sang ví khách
            var listedIds = bookings.Select(b => b.Id).ToList();
            ViewBag.WalletPaidIds = (await _unitOfWork.Context.BankTransactions.AsNoTracking()
                .Where(t => t.Type == BankTransactionType.Payment && t.BookingId != null && listedIds.Contains(t.BookingId.Value))
                .Select(t => t.BookingId!.Value).ToListAsync()).ToHashSet();
            ViewBag.PendingTotal = await _unitOfWork.Bookings.Query()
                .Where(b => b.Court != null && ids.Contains(b.Court.FacilityId) && b.PaymentStatus == PaymentStatus.RefundPending)
                .SumAsync(b => (decimal?)(b.RefundAmount ?? b.TotalAmount)) ?? 0;
            return View(bookings);
        }

        /// <summary>
        /// Tiền mặt nhân viên thu trong một ngày: tổng theo từng người để đối chiếu với số tiền họ nộp, và các đơn thu khác giá niêm yết.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> Cash(int? facilityId, string? date)
        {
            var facilities = await ManagedFacilities().OrderBy(f => f.Name).ToListAsync();
            var ids = facilities.Select(f => f.Id).ToList();
            if (facilityId > 0 && ids.Contains(facilityId.Value)) ids = new List<int> { facilityId.Value };
            var day = DateOnly.TryParse(date, out var parsed) ? parsed : DateOnly.FromDateTime(VnTime.Today);
            var from = VnTime.ToUtc(day.ToDateTime(TimeOnly.MinValue));
            var to = from.AddDays(1);

            var logs = await _unitOfWork.Context.BookingLogs.AsNoTracking()
                .Include(l => l.Booking).ThenInclude(b => b!.Court).ThenInclude(c => c!.Facility)
                .Where(l => l.Amount != null && l.CreatedAt >= from && l.CreatedAt < to && ids.Contains(l.Booking!.Court!.FacilityId))
                .OrderBy(l => l.CreatedAt)
                .ToListAsync();
            return View(new CashReportViewModel
            {
                Date = day,
                SelectedFacilityId = facilityId,
                Facilities = facilities,
                Entries = logs
            });
        }

        /// <summary>Hoàn tiền theo khiếu nại cho đơn đã chơi xong.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RefundComplaint(int bookingId, long? amount, string? reason, [FromServices] IPaymentService payments)
        {
            var result = await payments.RefundComplaintAsync(bookingId, GetCurrentUserId(), amount ?? 0, reason);
            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            return BackToReferer(nameof(BookingDeskController.Bookings));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AppRoles.Owner)]
        public async Task<IActionResult> MarkRefunded(int bookingId, string? note, [FromServices] IPaymentService payments)
        {
            var booking = await _unitOfWork.Bookings.Query().FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null || !await CanManageCourtAsync(booking.CourtId)) return DenyAccess();

            bool paidByWallet = await _unitOfWork.Context.BankTransactions
                .AnyAsync(t => t.BookingId == bookingId && t.Type == BankTransactionType.Payment);
            if (paidByWallet)
            {
                var refund = await payments.RefundToWalletAsync(bookingId, GetCurrentUserId(), note);
                TempData[refund.Success ? "SuccessMessage" : "ErrorMessage"] = refund.Message;
            }
            else
            {
                var result = await _bookingService.MarkRefundedAsync(bookingId, note, GetCurrentUserId());
                TempData[result.IsSuccess ? "SuccessMessage" : "ErrorMessage"] = result.Message;
            }
            return BackToReferer(nameof(Refunds));
        }
    }
}
