using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Repositories;
using DACN.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static DACN.Areas.Admin.Controllers.UserController;

namespace DACN.Areas.Owner.Controllers
{
    /// <summary>
    /// Tin nhắn nội bộ: Chủ sân nhắn cho Quản lý sân và ngược lại.
    /// Trang tự lấy tin mới mỗi vài giây (không cần tải lại).
    /// </summary>
    [Area("Owner")]
    [Authorize(Roles = AppRoles.Staff)]
    public class MessagesController : Controller
    {
        private readonly IMessageService _messages;

        public MessagesController(IMessageService messages) => _messages = messages;

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

        public class MessagesViewModel
        {
            public List<ChatContact> Contacts { get; set; } = new();
            public ChatContact? Selected { get; set; }
            public List<DirectMessage> Messages { get; set; } = new();
            public int LastSeenId { get; set; }
            public string MeId { get; set; } = string.Empty;

            /// <summary>Cụm sân để giao khi Chủ sân tạo Quản lý sân mới ngay tại khung chat (Quản lý sân xem thì để trống).</summary>
            public List<FacilityOption> Facilities { get; set; } = new();
        }

        [HttpGet]
        public async Task<IActionResult> Index(string? with, [FromServices] IUnitOfWork unitOfWork)
        {
            var vm = new MessagesViewModel { MeId = UserId };
            if (!string.IsNullOrEmpty(with))
            {
                vm.Selected = await _messages.GetContactAsync(UserId, with);
                if (vm.Selected == null)
                {
                    TempData["ErrorMessage"] = "Không nhắn tin được với tài khoản này.";
                    return RedirectToAction(nameof(Index), new { with = (string?)null });
                }
                await _messages.MarkThreadReadAsync(UserId, with);
                vm.Messages = await _messages.GetThreadAsync(UserId, with);
                vm.LastSeenId = await _messages.LastSeenIdAsync(UserId, with);
                vm.Selected.Unread = 0;
            }
            vm.Contacts = await _messages.GetContactsAsync(UserId);
            if (User.IsInRole(AppRoles.Owner))
                vm.Facilities = await unitOfWork.Context.Facilities.OrderBy(f => f.Name).Select(f => new FacilityOption(f.Id, f.Name)).ToListAsync();
            return View(vm);
        }

        /// <summary>Danh bạ bên trái (HTML): trang đang mở gọi lại khi danh sách người nhắn được thay đổi.</summary>
        [HttpGet]
        public async Task<IActionResult> Contacts(string? with)
        {
            var contacts = await _messages.GetContactsAsync(UserId);
            return PartialView("_Contacts", new MessagesViewModel { MeId = UserId, Contacts = contacts, Selected = contacts.Find(c => c.Id == with) });
        }

        private static object ToJson(DirectMessage m, string me) => new
        {
            id = m.Id,
            mine = m.SenderId == me,
            content = m.Content,
            time = VnTime.FromUtc(m.CreatedAt).ToString("HH:mm"),
            day = VnTime.FromUtc(m.CreatedAt).ToString("dd/MM/yyyy")
        };

        private bool WantsJson => Request.Headers.Accept.ToString().Contains("application/json");

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Send(string recipientId, string? content)
        {
            var result = await _messages.SendAsync(UserId, recipientId, content);
            if (WantsJson)
            {
                return result.IsSuccess
                    ? Json(new { ok = true, message = ToJson(result.Message!, UserId) })
                    : Json(new { ok = false, error = result.Error });
            }

            if (!result.IsSuccess) TempData["ErrorMessage"] = result.Error;
            return RedirectToAction(nameof(Index), new { with = recipientId });
        }

        /// <summary>Tin mới trong cuộc trò chuyện đang mở + số chưa đọc của từng người (gọi định kỳ bằng AJAX).</summary>
        [HttpGet]
        public async Task<IActionResult> Poll(string? with, int afterId = 0)
        {
            object[] newMessages = Array.Empty<object>();
            var lastSeenId = 0;
            if (!string.IsNullOrEmpty(with) && await _messages.GetContactAsync(UserId, with) != null)
            {
                var list = await _messages.GetThreadAsync(UserId, with, afterId);
                if (list.Any(m => m.SenderId == with)) await _messages.MarkThreadReadAsync(UserId, with);
                newMessages = list.Select(m => ToJson(m, UserId)).ToArray();
                lastSeenId = await _messages.LastSeenIdAsync(UserId, with);
            }

            var contacts = await _messages.GetContactsAsync(UserId);
            return Json(new
            {
                messages = newMessages,
                lastSeenId,
                unreadTotal = contacts.Sum(c => c.Id == with ? 0 : c.Unread),
                contacts = contacts.Select(c => new
                {
                    id = c.Id,
                    unread = c.Id == with ? 0 : c.Unread,
                    last = c.LastMessage == null ? null : (c.LastFromMe ? "Bạn: " : "") + c.LastMessage,
                    lastAt = VnTime.FromUtc(c.LastAt)?.ToString(VnTime.FromUtc(c.LastAt.Value).Date == VnTime.Today ? "HH:mm" : "dd/MM")
                })
            });
        }

        /// <summary>Số tin chưa đọc cho huy hiệu trên thanh menu.</summary>
        [HttpGet]
        public async Task<IActionResult> UnreadCount()
            => Json(new { count = await _messages.CountUnreadAsync(UserId) });
    }
}
