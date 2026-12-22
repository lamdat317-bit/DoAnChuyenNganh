using System;
using System.Linq;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.Enums;
using DACN.Models.ViewModels;
using DACN.Repositories;
using DACN.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DACN.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = AppRoles.Owner)]
    public class DashboardController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly UserManager<ApplicationUser> _userManager;

        public DashboardController(IUnitOfWork unitOfWork, UserManager<ApplicationUser> userManager)
        {
            _unitOfWork = unitOfWork;
            _userManager = userManager;
        }

        // GET: /Admin/Dashboard
        public async Task<IActionResult> Index()
        {
            var users = await _userManager.Users.Select(u => u.Role).ToListAsync();

            var facilities = await _unitOfWork.Facilities.Query()
                .Include(f => f.Owner)
                .Include(f => f.SportType)
                .Include(f => f.Courts)
                .Include(f => f.Reviews)
                .OrderBy(f => f.Name)
                .ToListAsync();

            // SQL Server cộng sẵn theo cụm sân và tháng: số dòng trả về không tăng theo số đơn
            var totals = await _unitOfWork.Bookings.Query().SelectRevenue()
                .GroupBy(r => new { r.FacilityId, r.Date.Year, r.Date.Month })
                .Select(g => new { g.Key.FacilityId, g.Key.Year, g.Key.Month, Count = g.Count(), Revenue = g.Sum(r => r.Revenue) })
                .ToListAsync();

            var today = DateOnly.FromDateTime(VnTime.Today);
            var monthStart = new DateOnly(today.Year, today.Month, 1);
            var thisMonth = totals.Where(t => t.Year == monthStart.Year && t.Month == monthStart.Month).ToList(); // đơn đặt trước cho tháng sau không tính
            var reviews = facilities.SelectMany(f => f.Reviews).ToList();
            var facilityById = facilities.ToDictionary(f => f.Id);

            var vm = new AdminDashboardViewModel
            {
                TotalUsers = users.Count,
                TotalCustomers = users.Count(r => r == UserRole.Customer),
                TotalManagers = users.Count(r => r == UserRole.FacilityManager),
                TotalFacilities = facilities.Count,
                TotalCourts = facilities.Sum(f => f.Courts.Count),
                TotalBookings = totals.Sum(t => t.Count),
                BookingsThisMonth = thisMonth.Sum(t => t.Count),
                RevenueThisMonth = thisMonth.Sum(t => t.Revenue),
                RevenueAllTime = totals.Sum(t => t.Revenue),
                TotalReviews = reviews.Count,
                AverageRating = reviews.Count > 0 ? reviews.Average(r => r.Rating) : 0
            };

            for (int i = 11; i >= 0; i--)
            {
                var m = monthStart.AddMonths(-i);
                var month = totals.Where(t => t.Year == m.Year && t.Month == m.Month).ToList();
                vm.MonthlyRevenue.Add(new ChartPoint
                {
                    Label = m.ToString("MM/yyyy"),
                    Value = month.Sum(t => t.Revenue),
                    Count = month.Sum(t => t.Count)
                });
            }

            vm.BookingsBySport = totals
                .Where(t => facilityById.ContainsKey(t.FacilityId))
                .GroupBy(t => facilityById[t.FacilityId].SportType?.Name ?? "Khác")
                .Select(g => new ChartPoint { Label = g.Key, Count = g.Sum(t => t.Count), Value = g.Sum(t => t.Revenue) })
                .OrderByDescending(p => p.Count)
                .ToList();

            vm.Facilities = facilities.Select(f =>
            {
                var fb = totals.Where(t => t.FacilityId == f.Id).ToList();
                return new AdminFacilityRow
                {
                    Id = f.Id,
                    Name = f.Name,
                    Address = f.Address,
                    SportName = f.SportType?.Name ?? "",
                    OwnerName = f.Owner?.FullName ?? "(không rõ)",
                    OwnerEmail = f.Owner?.Email,
                    CourtCount = f.Courts.Count,
                    BookingCount = fb.Sum(t => t.Count),
                    Revenue = fb.Sum(t => t.Revenue),
                    ReviewCount = f.Reviews.Count,
                    AverageRating = f.Reviews.Count > 0 ? f.Reviews.Average(r => r.Rating) : 0
                };
            }).OrderByDescending(r => r.Revenue).ToList();

            vm.RecentBookings = await _unitOfWork.Bookings.Query()
                .Include(b => b.Customer)
                .Include(b => b.Court).ThenInclude(c => c!.Facility)
                .OrderByDescending(b => b.CreatedAt)
                .Take(8)
                .ToListAsync();

            return View(vm);
        }
    }
}
