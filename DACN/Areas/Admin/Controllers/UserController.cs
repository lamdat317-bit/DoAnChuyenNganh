using System;
using System.Collections.Generic;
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
    public class UserController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IUnitOfWork _unitOfWork;

        public UserController(UserManager<ApplicationUser> userManager, IUnitOfWork unitOfWork)
        {
            _userManager = userManager;
            _unitOfWork = unitOfWork;
        }

        // GET: /Admin/User/Index
        public async Task<IActionResult> Index(string? role, string? search)
        {
            var query = _userManager.Users.AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLower();
                query = query.Where(u => u.FullName.ToLower().Contains(s) || 
                                         (u.Email != null && u.Email.ToLower().Contains(s)) ||
                                         (u.PhoneNumber != null && u.PhoneNumber.Contains(s)));
                ViewBag.Search = search;
            }

            if (!string.IsNullOrWhiteSpace(role) && Enum.TryParse<UserRole>(role, true, out var parsedRole))
            {
                query = query.Where(u => u.Role == parsedRole);
                ViewBag.SelectedRole = role;
            }

            var roles = await _userManager.Users.Select(u => u.Role).ToListAsync();
            ViewBag.TotalUsers = roles.Count;
            ViewBag.TotalCustomers = roles.Count(r => r == UserRole.Customer);
            ViewBag.TotalManagers = roles.Count(r => r == UserRole.FacilityManager);
            ViewBag.TotalOwners = roles.Count(r => r == UserRole.Owner);

            // Đang hoạt động: truy cập trong vài phút gần nhất, chưa đăng xuất, không bị khóa
            var onlineSince = UserPresence.OnlineSinceUtc(DateTime.UtcNow);
            var nowOffset = DateTimeOffset.UtcNow;
            ViewBag.OnlineCount = await _userManager.Users.CountAsync(u => u.LastSeenAt > onlineSince
                && (u.LastSignedOutAt == null || u.LastSeenAt > u.LastSignedOutAt)
                && (u.LockoutEnd == null || u.LockoutEnd <= nowOffset));

            var users = await query.OrderByDescending(u => u.CreatedAt).ToListAsync();

            // Cụm sân mà từng Quản lý sân đang được giao (hiển thị cạnh vai trò)
            var db = _unitOfWork.Context;
            ViewBag.FacilitiesByManager = (await db.FacilityStaffs
                    .Select(s => new { s.UserId, s.Facility!.Name })
                    .ToListAsync())
                .GroupBy(x => x.UserId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Name).OrderBy(n => n).ToList());
            ViewBag.AllFacilities = await db.Facilities
                .OrderBy(f => f.Name)
                .Select(f => new FacilityOption(f.Id, f.Name))
                .ToListAsync();
            return View(users);
        }

        /// <summary>
        /// Chủ sân thấy và thao tác được mọi cụm sân, kể cả hủy đơn và hoàn tiền từ ví người sở hữu cụm sân.
        /// Vì vậy không cấp thêm Chủ sân: người phụ giúp dùng vai trò Quản lý sân, chỉ vận hành cụm được giao.
        /// </summary>
        private const string SingleOwnerMessage =
            "Hệ thống chỉ có một Chủ sân nhận tiền và có toàn quyền. Hãy dùng vai trò Quản lý sân rồi giao cụm sân cho người này.";

        // POST: /Admin/User/CreateManager - Chủ sân cấp tài khoản Quản lý sân (kèm cụm sân được giao)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateManager(CreateManagerViewModel model, [FromServices] IBankService bank,
            [FromServices] INotificationService notifications, string? returnUrl, bool openChat = false)
        {
            // Tạo từ nút "Thêm quản lý" trên thẻ cụm sân thì quay lại trang Quản lý sân, tạo từ khung chat thì quay lại trang Tin nhắn
            IActionResult Back() => openChat ? RedirectToAction("Index", "Messages", new { area = "Owner" })
                : !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl)
                : RedirectToAction(nameof(Index));

            if (model.Role == UserRole.Owner)
            {
                TempData["ErrorMessage"] = SingleOwnerMessage;
                return Back();
            }
            if (!ModelState.IsValid || model.Role != UserRole.FacilityManager)
            {
                var firstError = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault(m => !string.IsNullOrEmpty(m));
                TempData["ErrorMessage"] = "Thông tin tạo tài khoản không hợp lệ: " + (firstError ?? "vui lòng kiểm tra lại.");
                return Back();
            }

            var existing = await _userManager.FindByEmailAsync(model.Email);
            if (existing != null)
            {
                TempData["ErrorMessage"] = $"Email '{model.Email}' đã được đăng ký trong hệ thống.";
                return Back();
            }

            var user = new ApplicationUser
            {
                UserName = model.Email.Trim(),
                Email = model.Email.Trim(),
                FullName = model.FullName.Trim(),
                PhoneNumber = model.PhoneNumber.Trim(),
                Role = UserRole.FacilityManager,
                CreatedAt = DateTime.UtcNow,
                EmailConfirmed = true
            };

            var result = await _userManager.CreateAsync(user, model.Password);

            if (result.Succeeded)
            {
                await bank.EnsureAccountAsync(user.Id); // mỗi tài khoản có sẵn 1 ví ngân hàng ảo

                var assignedNames = new List<string>();
                if (model.FacilityIds is { Count: > 0 })
                {
                    var db = _unitOfWork.Context;
                    var facilities = await db.Facilities.Where(f => model.FacilityIds.Contains(f.Id)).Select(f => new { f.Id, f.Name }).ToListAsync();
                    db.FacilityStaffs.AddRange(facilities.Select(f => new FacilityStaff { FacilityId = f.Id, UserId = user.Id, AssignedAt = DateTime.UtcNow }));
                    await db.SaveChangesAsync();
                    assignedNames = facilities.Select(f => f.Name).ToList();

                    if (assignedNames.Count > 0)
                    {
                        await notifications.NotifyUserAsync(user.Id,
                            assignedNames.Count == 1 ? $"Bạn được giao quản lý {assignedNames[0]}" : $"Bạn được giao quản lý {assignedNames.Count} cụm sân",
                            "Chủ sân vừa giao cho bạn phụ trách: bảng lịch, đơn đặt sân, soát vé, bảo trì và bảng giá.",
                            "/Owner/Facility/Index", "bi-person-badge", "blue");
                    }
                }

                var note = assignedNames.Count == 1 ? $" Đã giao quản lý {assignedNames[0]}."
                    : assignedNames.Count > 1 ? $" Đã giao {assignedNames.Count} cụm sân."
                    : " Chưa giao cụm sân nào, hãy giao ở trang Quản lý sân.";
                TempData["SuccessMessage"] = $"Đã cấp tài khoản [{AppRoles.Label(UserRole.FacilityManager)}] cho {user.FullName} ({user.Email}).{note}";
                // Tạo từ khung chat: mở luôn cuộc trò chuyện với người vừa tạo
                if (openChat) return RedirectToAction("Index", "Messages", new { area = "Owner", with = user.Id });
            }
            else
            {
                TempData["ErrorMessage"] = "Lỗi khi tạo tài khoản: " + string.Join("; ", result.Errors.Select(e => e.Description));
            }

            return Back();
        }

        // POST: /Admin/User/DeleteUser
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteUser(string id)
        {
            var user = await _userManager.FindByIdAsync(id);
            if (user == null)
            {
                TempData["ErrorMessage"] = "Tài khoản không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            // Không tự xóa mình, không xóa Chủ sân cuối cùng còn hoạt động (mất quyền quản trị hệ thống)
            var protectedReason = await ProtectedReasonAsync(user);
            if (protectedReason != null)
            {
                TempData["ErrorMessage"] = protectedReason;
                return RedirectToAction(nameof(Index));
            }

            // Đơn đặt sân, cụm sân, bài đăng kèo, yêu cầu ghép đội đều tham chiếu tới tài khoản bằng khóa ngoại Restrict
            // => tài khoản đã phát sinh dữ liệu thì không xóa được (tránh lỗi 500 và mất lịch sử giao dịch).
            bool hasRelatedData =
                await _unitOfWork.Bookings.AnyAsync(b => b.CustomerId == id)
                || await _unitOfWork.Facilities.AnyAsync(f => f.OwnerId == id)
                || await _unitOfWork.MatchPosts.AnyAsync(p => p.CreatorId == id)
                || await _unitOfWork.MatchJoinRequests.AnyAsync(r => r.UserId == id)
                || await _unitOfWork.Reviews.Query().IgnoreQueryFilters().AnyAsync(r => r.CustomerId == id); // kể cả đánh giá đã bị gỡ (vẫn còn trong DB)

            if (hasRelatedData)
            {
                TempData["ErrorMessage"] = $"Không thể xóa tài khoản {user.FullName} ({user.Email}) vì đã phát sinh đơn đặt sân, cụm sân hoặc bài đăng ghép đội.";
                return RedirectToAction(nameof(Index));
            }

            // Mỗi tài khoản đều có 1 ví ngân hàng ảo (khóa ngoại Restrict tới tài khoản).
            // Ví đã có số dư / giao dịch là lịch sử tiền tệ => giữ lại, không xóa tài khoản.
            var db = _unitOfWork.Context;
            var wallet = await db.BankAccounts.FirstOrDefaultAsync(a => a.OwnerId == id);
            if (wallet != null && (wallet.Balance != 0
                || await db.BankTransactions.AnyAsync(t => t.FromAccountId == wallet.Id || t.ToAccountId == wallet.Id)))
            {
                TempData["ErrorMessage"] = $"Không thể xóa tài khoản {user.FullName} ({user.Email}) vì ví đã có số dư hoặc lịch sử giao dịch. Hãy dùng \"Khóa tài khoản\" thay thế.";
                return RedirectToAction(nameof(Index));
            }

            // Xóa ví trống rồi xóa tài khoản trong cùng 1 transaction: lỗi giữa chừng thì không mất ví
            await using var transaction = await db.Database.BeginTransactionAsync();
            try
            {
                if (wallet != null)
                {
                    db.BankAccounts.Remove(wallet);
                    await db.SaveChangesAsync();
                }

                // Tin nhắn nội bộ (khóa ngoại Restrict tới tài khoản)
                await db.DirectMessages.Where(m => m.SenderId == id || m.RecipientId == id).ExecuteDeleteAsync();

                // Lượt nạp VNPay bỏ dở / thất bại (không có tiền vào ví). Lượt thành công luôn có giao dịch ví nên đã bị chặn ở trên
                await db.VnPayTopUps.Where(t => t.UserId == id && t.BankTransactionId == null).ExecuteDeleteAsync();

                var result = await _userManager.DeleteAsync(user);
                if (result.Succeeded)
                {
                    await transaction.CommitAsync();
                    TempData["SuccessMessage"] = $"Đã xóa tài khoản {user.FullName} ({user.Email}) thành công!";
                }
                else
                {
                    TempData["ErrorMessage"] = "Không thể xóa tài khoản này.";
                }
            }
            catch (DbUpdateException)
            {
                // Dữ liệu mới phát sinh cùng lúc (vd vừa đặt sân / nạp tiền): báo lỗi thay vì trang 500
                db.ChangeTracker.Clear();
                TempData["ErrorMessage"] = $"Không thể xóa tài khoản {user.FullName} vì tài khoản vừa phát sinh dữ liệu mới. Hãy dùng \"Khóa tài khoản\" thay thế.";
            }

            return RedirectToAction(nameof(Index));
        }

        // POST: /Admin/User/ChangeRole - Đổi vai trò tài khoản (Khách hàng / Quản lý sân)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangeRole(string id, UserRole role)
        {
            var user = await _userManager.FindByIdAsync(id);
            if (user == null || !Enum.IsDefined(role))
            {
                TempData["ErrorMessage"] = "Tài khoản hoặc vai trò không hợp lệ.";
                return RedirectToAction(nameof(Index));
            }

            if (user.Role == role)
                return RedirectToAction(nameof(Index));

            if (role == UserRole.Owner)
            {
                TempData["ErrorMessage"] = SingleOwnerMessage;
                return RedirectToAction(nameof(Index));
            }

            var protectedReason = await ProtectedReasonAsync(user);
            if (protectedReason != null)
            {
                TempData["ErrorMessage"] = protectedReason;
                return RedirectToAction(nameof(Index));
            }

            // Tiền đặt sân của cụm sân chảy vào ví của Chủ sân sở hữu => không hạ quyền người đang sở hữu cụm sân
            if (user.Role == UserRole.Owner && await _unitOfWork.Facilities.AnyAsync(f => f.OwnerId == id))
            {
                TempData["ErrorMessage"] = $"{user.FullName} đang sở hữu cụm sân (nhận tiền đặt sân) nên không thể hạ quyền.";
                return RedirectToAction(nameof(Index));
            }

            var db = _unitOfWork.Context;
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                // Rời vai trò Quản lý sân => bỏ toàn bộ phân công cụm sân (Chủ sân đã có quyền trên mọi cụm sân)
                if (user.Role == UserRole.FacilityManager)
                    await db.FacilityStaffs.Where(s => s.UserId == id).ExecuteDeleteAsync();

                user.Role = role;
                await _userManager.UpdateAsync(user);
                // Đổi security stamp để cookie của người đó được làm mới với quyền mới
                await _userManager.UpdateSecurityStampAsync(user);
                await tx.CommitAsync();
            }

            var hint = role == UserRole.FacilityManager ? " Hãy giao cụm sân cho người này ở trang Quản lý sân." : "";
            TempData["SuccessMessage"] = $"Đã đổi vai trò của {user.FullName} thành {AppRoles.Label(role)}.{hint}";
            return RedirectToAction(nameof(Index));
        }

        // POST: /Admin/User/ToggleLock - Khóa / Mở khóa tài khoản
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleLock(string id)
        {
            var user = await _userManager.FindByIdAsync(id);
            if (user == null)
            {
                TempData["ErrorMessage"] = "Tài khoản không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            bool isLocked = user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTimeOffset.UtcNow;
            if (!isLocked)
            {
                var protectedReason = await ProtectedReasonAsync(user);
                if (protectedReason != null)
                {
                    TempData["ErrorMessage"] = protectedReason;
                    return RedirectToAction(nameof(Index));
                }
            }
            await _userManager.SetLockoutEnabledAsync(user, true);
            await _userManager.SetLockoutEndDateAsync(user, isLocked ? null : DateTimeOffset.MaxValue);
            await _userManager.UpdateSecurityStampAsync(user);

            TempData["SuccessMessage"] = isLocked
                ? $"Đã mở khóa tài khoản {user.FullName}."
                : $"Đã khóa tài khoản {user.FullName}. Người này sẽ bị đăng xuất và không thể đăng nhập.";
            return RedirectToAction(nameof(Index));
        }

        /// <summary>
        /// Lý do không được khóa / xóa / đổi vai trò tài khoản này (null = được phép):
        /// chính mình, hoặc Chủ sân cuối cùng còn hoạt động (mất Chủ sân thì không ai quản trị được hệ thống).
        /// </summary>
        private async Task<string?> ProtectedReasonAsync(ApplicationUser user)
        {
            if (user.Id == _userManager.GetUserId(User))
                return "Không thể thao tác lên chính tài khoản của bạn.";

            if (user.Role == UserRole.Owner)
            {
                var now = DateTimeOffset.UtcNow;
                bool otherActiveOwner = await _userManager.Users.AnyAsync(u =>
                    u.Id != user.Id && u.Role == UserRole.Owner && (u.LockoutEnd == null || u.LockoutEnd < now));
                if (!otherActiveOwner)
                    return $"{user.FullName} là Chủ sân cuối cùng còn hoạt động nên không thể khóa, xóa hay hạ quyền.";
            }
            return null;
        }

        public record FacilityOption(int Id, string Name);
    }
}

