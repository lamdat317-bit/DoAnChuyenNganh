using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.Enums;
using DACN.Models.ViewModels;
using DACN.Repositories;
using DACN.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace DACN.Controllers
{
    [Authorize]
    public class TeamworkController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;

        private readonly DACN.Services.INotificationService _notifications;
        private readonly IMatchmakingService _matchmaking;

        public TeamworkController(IUnitOfWork unitOfWork, DACN.Services.INotificationService notifications, IMatchmakingService matchmaking)
        {
            _unitOfWork = unitOfWork;
            _notifications = notifications;
            _matchmaking = matchmaking;
        }

        /// <summary>Thẻ kèo hiển thị ở sảnh (dùng chung cho danh sách kèo và danh sách gợi ý).</summary>
        private static MatchPostCardDto ToCard(MatchPost p, MatchSuggestion? suggestion = null) => new()
        {
            Id = p.Id,
            Title = p.Title,
            SportName = p.SportType?.Name ?? "Thể thao",
            SportIconCss = p.SportType?.IconCss,
            VenueName = p.VenueName,
            VenueAddress = p.VenueAddress,
            PostType = p.PostType,
            MatchDate = p.MatchDate,
            StartTime = p.StartTime,
            EndTime = p.EndTime,
            SkillLevel = p.SkillLevel,
            TotalSlots = p.TotalSlots,
            CurrentSlots = p.CurrentSlots,
            CostPerPerson = p.CostPerPerson,
            CostSharingNote = p.CostSharingNote,
            Status = p.Status,
            CreatorName = p.Creator?.FullName ?? "Đội trưởng",
            CreatedAt = p.CreatedAt,
            TeamName = p.TeamName,
            HasBooking = p.BookingId != null,
            OpponentTeamName = p.IsOpponentSearch()
                ? p.JoinRequests.Where(r => r.Status == JoinRequestStatus.Accepted).Select(r => r.TeamDisplayName()).FirstOrDefault()
                : null,
            PendingTeamCount = p.IsOpponentSearch() ? p.JoinRequests.Count(r => r.Status == JoinRequestStatus.Pending) : 0,
            MatchScore = suggestion?.Score,
            MatchReasons = suggestion?.Reasons.ToList() ?? new List<string>()
        };

        private string GetCurrentUserId()
        {
            return User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        }

        private const string StaleMessage = "Kèo vừa được cập nhật ở nơi khác. Vui lòng xem lại rồi thử lại.";

        private IActionResult BackToDetail(int postId, string error)
        {
            TempData["ErrorMessage"] = error;
            return RedirectToAction(nameof(Detail), new { id = postId });
        }

        /// <summary>
        /// Lưu thay đổi của kèo và yêu cầu tham gia. Mọi thao tác đều ghi lại dòng kèo để RowVersion đổi:
        /// hai thao tác cùng lúc (2 lượt duyệt, duyệt và rút lui...) thì lượt sau trả về false thay vì ghi đè số người.
        /// </summary>
        private async Task<bool> TrySaveAsync(MatchPost? post)
        {
            var db = _unitOfWork.Context;
            if (post != null) db.Entry(post).Property(p => p.Status).IsModified = true;
            try
            {
                await _unitOfWork.CompleteAsync();
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                return false;
            }
        }

        private static string PlayerLock(string userId) => $"match-player:{userId}";

        /// <summary>Kèo (chưa bị hủy) đang gắn với đơn đặt sân này, nếu có — mỗi đơn chỉ 1 kèo.</summary>
        private async Task<int?> FindActivePostIdForBookingAsync(int bookingId)
        {
            return await _unitOfWork.MatchPosts.Query()
                .Where(p => p.BookingId == bookingId && p.Status != MatchPostStatus.Cancelled)
                .Select(p => (int?)p.Id)
                .FirstOrDefaultAsync();
        }

        // 1. Bảng tin Kèo Thể Thao / Ghép Đội
        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> Index(int? sportTypeId, MatchPostType? postType, MatchSkillLevel? skillLevel, string? keyword, DateOnly? date)
        {
            var query = _unitOfWork.MatchPosts.Query()
                .Include(p => p.SportType)
                .Include(p => p.Creator)
                .Include(p => p.JoinRequests)
                    .ThenInclude(r => r.User)
                .AsQueryable();

            // Tự ẩn các kèo đã qua giờ bắt đầu (không cần xóa thủ công)
            query = DACN.Services.MatchPostQueries.NotStarted(query)
                .Where(p => p.Status != MatchPostStatus.Cancelled);

            // Số liệu tổng (thẻ thống kê + tab nhanh) không phụ thuộc bộ lọc đang chọn
            var openPosts = DACN.Services.MatchPostQueries.NotStarted(_unitOfWork.MatchPosts.Query())
                .Where(p => p.Status == MatchPostStatus.Open);
            int totalOpen = await openPosts.CountAsync();
            int totalTeammates = await openPosts.CountAsync(p => p.PostType == MatchPostType.FindTeammates);
            int totalOpponent = await openPosts.CountAsync(p => p.PostType == MatchPostType.FindOpponent);

            if (sportTypeId.HasValue && sportTypeId.Value > 0)
            {
                query = query.Where(p => p.SportTypeId == sportTypeId.Value);
            }

            if (postType.HasValue)
            {
                query = query.Where(p => p.PostType == postType.Value);
            }

            if (skillLevel.HasValue && skillLevel.Value != MatchSkillLevel.All)
            {
                query = query.Where(p => p.SkillLevel == skillLevel.Value || p.SkillLevel == MatchSkillLevel.All);
            }

            if (date.HasValue)
            {
                query = query.Where(p => p.MatchDate == date.Value);
            }

            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var lower = keyword.Trim().ToLower();
                query = query.Where(p => p.Title.ToLower().Contains(lower) ||
                                         p.VenueName.ToLower().Contains(lower) ||
                                         (p.TeamName != null && p.TeamName.ToLower().Contains(lower)) ||
                                         (p.VenueAddress != null && p.VenueAddress.ToLower().Contains(lower)));
            }

            var posts = await query
                .OrderByDescending(p => p.CreatedAt)
                .ToListAsync();

            var sportTypes = await _unitOfWork.SportTypes.GetAllAsync();

            var postDtos = posts.Select(p => ToCard(p)).ToList();

            var vm = new TeamworkIndexViewModel
            {
                Posts = postDtos,
                SportTypes = sportTypes.ToList(),
                SelectedSportTypeId = sportTypeId,
                SelectedPostType = postType,
                SelectedSkillLevel = skillLevel,
                SelectedDate = date,
                Keyword = keyword,
                TotalOpenMatches = totalOpen,
                TotalTeammateRecruiting = totalTeammates,
                TotalOpponentSearching = totalOpponent
            };

            // Ghép kèo tự động: chỉ khi đã đăng nhập (cần lịch sử chơi của người dùng)
            var me = GetCurrentUserId();
            if (!string.IsNullOrEmpty(me))
            {
                var (profile, suggestions) = await _matchmaking.SuggestAsync(me);
                vm.Profile = profile;
                vm.Suggestions = suggestions.Select(s => ToCard(s.Post, s)).ToList();
            }

            return View(vm);
        }

        // 2. Chi tiết Kèo & Sơ đồ Đội hình
        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> Detail(int id)
        {
            var post = await _unitOfWork.MatchPosts.Query()
                .Include(p => p.SportType)
                .Include(p => p.Creator)
                .Include(p => p.Facility)
                .Include(p => p.Booking)
                .Include(p => p.JoinRequests)
                    .ThenInclude(r => r.User)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (post == null)
            {
                TempData["ErrorMessage"] = "Kèo thi đấu không tồn tại hoặc đã bị gỡ.";
                return RedirectToAction(nameof(Index));
            }

            var currentUserId = GetCurrentUserId();
            bool isCreator = post.CreatorId == currentUserId;
            bool hasJoined = post.JoinRequests.Any(r => r.UserId == currentUserId && r.Status == JoinRequestStatus.Accepted);
            bool hasPendingRequest = post.JoinRequests.Any(r => r.UserId == currentUserId && r.Status == JoinRequestStatus.Pending);

            var acceptedMembers = post.JoinRequests
                .Where(r => r.Status == JoinRequestStatus.Accepted)
                .ToList();

            var pendingRequests = post.JoinRequests
                .Where(r => r.Status == JoinRequestStatus.Pending)
                .ToList();

            var vm = new MatchPostDetailViewModel
            {
                Post = post,
                IsCreator = isCreator,
                HasJoined = hasJoined,
                HasPendingRequest = hasPendingRequest,
                AcceptedMembers = acceptedMembers,
                PendingRequests = pendingRequests,
                MyRequest = string.IsNullOrEmpty(currentUserId) ? null
                    : post.JoinRequests.FirstOrDefault(r => r.UserId == currentUserId && r.Status != JoinRequestStatus.Rejected)
            };

            return View(vm);
        }

        // 3. Màn hình Đăng Kèo Mới (Hỗ trợ 1-Click từ Đơn Đặt Sân)
        [HttpGet]
        public async Task<IActionResult> Create(int? bookingId, MatchPostType? postType)
        {
            var model = new CreateMatchPostViewModel();
            if (postType == MatchPostType.FindOpponent)
            {
                // Có đội sẵn, tìm đội khác: mặc định đá 7 đấu 7, hai đội chia đôi tiền sân
                model.PostType = MatchPostType.FindOpponent;
                model.CurrentSlots = 7;
                model.TotalSlots = 14;
                model.CostSharingNote = "Hai đội chia đôi tiền sân";
            }
            var sportTypes = await _unitOfWork.SportTypes.GetAllAsync();
            ViewBag.SportTypes = new SelectList(sportTypes, "Id", "Name");

            var me = GetCurrentUserId();
            if (bookingId.HasValue)
            {
                var booking = await _unitOfWork.Bookings.Query()
                    .Include(b => b.Court)
                        .ThenInclude(c => c!.Facility)
                            .ThenInclude(f => f!.SportType)
                    .FirstOrDefaultAsync(b => b.Id == bookingId.Value && b.CustomerId == me);

                if (booking == null)
                {
                    TempData["ErrorMessage"] = "Không tìm thấy đơn đặt sân của bạn.";
                    return RedirectToAction("MyBookings", "Booking");
                }

                var blockReason = DACN.Services.BookingRules.GetMatchPostBlockReason(booking, VnTime.Now);
                if (blockReason != null)
                {
                    TempData["ErrorMessage"] = blockReason;
                    return RedirectToAction("MyBookings", "Booking");
                }

                var existingPostId = await FindActivePostIdForBookingAsync(booking.Id);
                if (existingPostId.HasValue)
                {
                    TempData["ErrorMessage"] = "Đơn đặt sân này đã có kèo rồi. Mỗi đơn chỉ tạo được 1 kèo.";
                    return RedirectToAction(nameof(Detail), new { id = existingPostId.Value });
                }

                {
                    model.BookingId = booking.Id;
                    model.FacilityId = booking.Court?.FacilityId;
                    model.SportTypeId = booking.Court?.Facility?.SportTypeId ?? 1;
                    model.VenueName = $"{booking.Court?.Name} - {booking.Court?.Facility?.Name}";
                    model.VenueAddress = booking.Court?.Facility?.Address;
                    model.MatchDate = booking.BookingDate;
                    model.StartTime = booking.StartTime;
                    model.EndTime = booking.EndTime;
                    model.Title = $"Kèo {booking.Court?.Facility?.SportType?.Name ?? "thể thao"} tại {booking.Court?.Facility?.Name} ngày {booking.BookingDate:dd/MM}";
                    var perTeam = MatchTeams.DefaultPlayersPerTeam(booking.Court?.Facility?.SportType?.Name, booking.Court?.CourtType);
                    model.TotalSlots = perTeam * 2; // cả hai bên trên sân cùng chia tiền
                    if (model.PostType == MatchPostType.FindOpponent) model.CurrentSlots = perTeam;
                    model.CostPerPerson = MatchTeams.CostPerPerson(booking.TotalAmount, model.TotalSlots);
                    model.CostSharingNote = $"Tổng tiền sân {booking.TotalAmount:N0} đ chia đều {model.TotalSlots} người";
                    ViewBag.BookingTotal = booking.TotalAmount;

                    if (model.PostType == MatchPostType.FindOpponent)
                    {
                        model.Title = $"Tìm đối {booking.Court?.Facility?.SportType?.Name ?? "giao lưu"} tại {booking.Court?.Facility?.Name} ngày {booking.BookingDate:dd/MM}";

                        model.CostSharingNote = $"Tổng tiền sân {booking.TotalAmount:N0} đ, hai đội chia đôi";
                    }
                }
            }

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(CreateMatchPostViewModel model)
        {
            var currentUser = GetCurrentUserId();

            bool isOpponent = model.PostType == MatchPostType.FindOpponent;
            if (isOpponent)
            {
                // Tìm đối: đội mình đã đủ người → chỉ cần "số người mỗi đội"; tổng = 2 đội
                ModelState.Remove(nameof(model.TotalSlots));
                if (string.IsNullOrWhiteSpace(model.TeamName))
                    ModelState.AddModelError(nameof(model.TeamName), "Vui lòng nhập tên đội của bạn để các đội khác biết bạn là ai.");
                if (model.CurrentSlots > MatchTeams.MaxPlayersPerTeam)
                    ModelState.AddModelError(nameof(model.CurrentSlots), $"Mỗi đội tối đa {MatchTeams.MaxPlayersPerTeam} người.");
                model.TotalSlots = model.CurrentSlots * 2;
            }
            else if (model.CurrentSlots >= model.TotalSlots)
            {
                ModelState.AddModelError(nameof(model.CurrentSlots), "Số người hiện có phải nhỏ hơn tổng số người cần.");
            }
            // Chỉ được gắn đơn đặt sân của chính mình, đã thanh toán, chưa hủy và chưa có kèo
            if (model.BookingId.HasValue)
            {
                var booking = await _unitOfWork.Bookings.Query()
                    .FirstOrDefaultAsync(b => b.Id == model.BookingId.Value && b.CustomerId == currentUser);
                if (booking == null)
                {
                    TempData["ErrorMessage"] = "Không tìm thấy đơn đặt sân của bạn.";
                    return RedirectToAction("MyBookings", "Booking");
                }

                var blockReason = DACN.Services.BookingRules.GetMatchPostBlockReason(booking, VnTime.Now);
                if (blockReason != null)
                {
                    TempData["ErrorMessage"] = blockReason;
                    return RedirectToAction("MyBookings", "Booking");
                }

                var existingPostId = await FindActivePostIdForBookingAsync(booking.Id);
                if (existingPostId.HasValue)
                {
                    TempData["ErrorMessage"] = "Đơn đặt sân này đã có kèo rồi. Mỗi đơn chỉ tạo được 1 kèo.";
                    return RedirectToAction(nameof(Detail), new { id = existingPostId.Value });
                }

                // Lấy cụm sân và ngày giờ từ chính đơn, không tin giá trị gửi lên từ form:
                // kèo phải diễn ra đúng khung giờ đã đặt sân (hủy đơn thì kèo hủy theo)
                ViewBag.BookingTotal = booking.TotalAmount;
                model.FacilityId = (await _unitOfWork.Courts.GetByIdAsync(booking.CourtId))?.FacilityId;
                model.MatchDate = booking.BookingDate;
                model.StartTime = booking.StartTime;
                model.EndTime = booking.EndTime;
                ModelState.Remove(nameof(model.MatchDate));
                ModelState.Remove(nameof(model.StartTime));
                ModelState.Remove(nameof(model.EndTime));
            }
            else if (model.FacilityId.HasValue)
            {
                // Kèo không gắn đơn: chỉ nhận cụm sân có thật và đang hiển thị công khai (không tin Id gửi lên từ form)
                var facilityId = model.FacilityId.Value;
                bool approved = await _unitOfWork.Facilities.AnyAsync(f => f.Id == facilityId
                    && f.ApprovalStatus == FacilityApprovalStatus.Approved);
                if (!approved) model.FacilityId = null;
            }

            // Kiểm tra ngày giờ SAU khi đã lấy theo đơn (nếu kèo gắn với đơn đặt sân)
            if (MatchTeams.NewPostStartError(model.MatchDate, model.StartTime, VnTime.Now) is { } startError)
                ModelState.AddModelError(startError.Field, startError.Message);
            if (model.EndTime <= model.StartTime)
                ModelState.AddModelError(nameof(model.EndTime), "Giờ kết thúc phải sau giờ bắt đầu.");

            // Môn thể thao phải có trong danh mục (Id sai sẽ gây lỗi khóa ngoại khi lưu)
            if (!await _unitOfWork.SportTypes.AnyAsync(s => s.Id == model.SportTypeId))
                ModelState.AddModelError(nameof(model.SportTypeId), "Vui lòng chọn môn thể thao hợp lệ.");

            // Đã đăng hoặc đã được nhận vào một kèo khác trùng giờ thì không thể có mặt ở cả hai nơi
            Task<string?> FindClashAsync() => MatchPostQueries.FindOverlapAsync(_unitOfWork.Context, currentUser,
                model.MatchDate, model.StartTime, model.EndTime, excludePostId: 0, includeOwnPosts: true);
            static string ClashMessage(string clash) => $"Bạn đang có kèo {clash} trùng giờ. Hãy xóa kèo đó (nếu bạn đăng) hoặc rút khỏi kèo đó trước khi đăng kèo mới.";
            if (ModelState.IsValid && await FindClashAsync() is { } clash)
                ModelState.AddModelError(string.Empty, ClashMessage(clash));

            if (!ModelState.IsValid)
            {
                var sportTypes = await _unitOfWork.SportTypes.GetAllAsync();
                ViewBag.SportTypes = new SelectList(sportTypes, "Id", "Name", model.SportTypeId);
                return View(model);
            }

            var currentUserId = GetCurrentUserId();

            var post = new MatchPost
            {
                CreatorId = currentUserId,
                SportTypeId = model.SportTypeId,
                FacilityId = model.FacilityId,
                BookingId = model.BookingId,
                Title = model.Title,
                VenueName = model.VenueName,
                VenueAddress = model.VenueAddress,
                Description = model.Description,
                PostType = model.PostType,
                TeamName = string.IsNullOrWhiteSpace(model.TeamName) ? null : model.TeamName.Trim(),
                MatchDate = model.MatchDate,
                StartTime = model.StartTime,
                EndTime = model.EndTime,
                SkillLevel = model.SkillLevel,
                TotalSlots = model.TotalSlots,
                CurrentSlots = model.CurrentSlots,
                CostPerPerson = model.CostPerPerson,
                CostSharingNote = model.CostSharingNote,
                ContactPhone = model.ContactPhone,
                Status = MatchPostStatus.Open,
                CreatedAt = DateTime.UtcNow
            };

            await using (var tx = await _unitOfWork.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                if (post.BookingId.HasValue)
                {
                    // Bấm Đăng kèo 2 lần liền: lượt sau chờ lượt trước rồi thấy đơn đã có kèo
                    await AppLock.AcquireAsync(_unitOfWork.Context, $"match-booking:{post.BookingId}");
                    if (await FindActivePostIdForBookingAsync(post.BookingId.Value) is { } duplicateId)
                        return BackToDetail(duplicateId, "Đơn đặt sân này đã có kèo rồi. Mỗi đơn chỉ tạo được 1 kèo.");
                }
                // Cùng khóa với lúc đội trưởng nhận người: hai thao tác cùng lúc không thể đưa một người vào hai kèo trùng giờ
                await AppLock.AcquireAsync(_unitOfWork.Context, PlayerLock(currentUserId));
                if (await FindClashAsync() is { } lateClash)
                {
                    TempData["ErrorMessage"] = ClashMessage(lateClash);
                    return RedirectToAction(nameof(MyMatches));
                }
                await _unitOfWork.MatchPosts.AddAsync(post);
                await _unitOfWork.CompleteAsync();
                await tx.CommitAsync();
            }

            TempData["SuccessMessage"] = isOpponent
                ? "Đã đăng kèo tìm đối! Các đội khác sẽ gửi lời nhận kèo, bạn chọn 1 đội phù hợp để chốt."
                : "Đăng bài tìm kèo thành công! Hãy chia sẻ để bạn bè và các tay chơi khác cùng tham gia.";
            return RedirectToAction(nameof(Detail), new { id = post.Id });
        }

        // 4. Xin Tham Gia Kèo (Join Request)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Join(int matchPostId, string? preferredPosition, string? contactPhone, string? message,
            string? teamName, int? teamSize)
        {
            var post = await _unitOfWork.MatchPosts.Query()
                .Include(p => p.JoinRequests)
                .FirstOrDefaultAsync(p => p.Id == matchPostId);

            if (post == null)
            {
                TempData["ErrorMessage"] = "Kèo không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            bool isOpponent = post.IsOpponentSearch();
            bool isClosed = post.Status != MatchPostStatus.Open
                || (isOpponent
                    ? post.JoinRequests.Any(r => r.Status == JoinRequestStatus.Accepted) // đã chốt được 1 đội
                    : post.CurrentSlots >= post.TotalSlots);
            if (isClosed)
            {
                TempData["ErrorMessage"] = isOpponent
                    ? "Rất tiếc! Kèo này đã chốt được đối hoặc đang tạm đóng."
                    : "Rất tiếc! Kèo này hiện đã đủ người hoặc tạm đóng.";
                return RedirectToAction(nameof(Detail), new { id = matchPostId });
            }

            if (isOpponent && string.IsNullOrWhiteSpace(teamName))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập tên đội của bạn để nhận kèo.";
                return RedirectToAction(nameof(Detail), new { id = matchPostId });
            }

            // Kèo Tìm đối: đội khách phải xấp xỉ số người chủ kèo yêu cầu (7 đấu 7 thì không nhận đội 3 người)
            if (isOpponent && post.TeamSizeError(teamSize) is { } sizeError)
            {
                return BackToDetail(matchPostId, sizeError);
            }

            if (post.MatchDate.ToDateTime(TimeOnly.FromTimeSpan(post.StartTime)) <= VnTime.Now)
            {
                TempData["ErrorMessage"] = "Kèo này đã diễn ra, không thể xin tham gia nữa.";
                return RedirectToAction(nameof(Detail), new { id = matchPostId });
            }

            var currentUserId = GetCurrentUserId();

            if (post.CreatorId == currentUserId)
            {
                TempData["ErrorMessage"] = "Bạn chính là Đội trưởng / Người tạo kèo này.";
                return RedirectToAction(nameof(Detail), new { id = matchPostId });
            }

            var tooLong = contactPhone?.Trim().Length > 20 ? "Số điện thoại tối đa 20 ký tự."
                : preferredPosition?.Trim().Length > 100 ? "Vị trí sở trường tối đa 100 ký tự."
                : message?.Trim().Length > 300 ? "Lời nhắn tối đa 300 ký tự."
                : null;
            if (tooLong != null) return BackToDetail(matchPostId, tooLong);

            var alreadySent = isOpponent ? "Bạn đã gửi lời nhận kèo này rồi." : "Bạn đã gửi yêu cầu gia nhập kèo này rồi.";
            var request = post.JoinRequests.FirstOrDefault(r => r.UserId == currentUserId);
            // Kèo Tìm đối: đội từng bị từ chối / bị hủy chốt được gửi lại khi kèo mở lại (dùng lại yêu cầu cũ).
            // Kèo Tìm đồng đội: đội trưởng đã từ chối / cho rời đội thì không gửi lại được, tránh làm phiền.
            if (request != null && !(isOpponent && request.Status == JoinRequestStatus.Rejected))
            {
                return BackToDetail(matchPostId, request.Status == JoinRequestStatus.Rejected
                    ? "Đội trưởng đã từ chối yêu cầu của bạn vào kèo này. Hãy thử tìm kèo khác nhé!"
                    : alreadySent);
            }

            var clash = await MatchPostQueries.FindOverlapAsync(_unitOfWork.Context, currentUserId, post.MatchDate, post.StartTime, post.EndTime,
                excludePostId: post.Id, includeOwnPosts: true);
            if (clash != null)
            {
                return BackToDetail(matchPostId, $"Bạn đã có kèo trùng giờ: {clash}. Hãy rút khỏi kèo đó trước khi xin vào kèo này.");
            }

            // Không nhập SĐT thì lấy số trong hồ sơ tài khoản (không tự điền số giả)
            if (string.IsNullOrWhiteSpace(contactPhone))
                contactPhone = (await _unitOfWork.Context.Users.FindAsync(currentUserId))?.PhoneNumber;

            if (request == null)
            {
                request = new MatchJoinRequest { MatchPostId = matchPostId, UserId = currentUserId };
                await _unitOfWork.MatchJoinRequests.AddAsync(request);
            }
            request.PreferredPosition = isOpponent ? null : preferredPosition?.Trim();
            request.ContactPhone = string.IsNullOrWhiteSpace(contactPhone) ? null : contactPhone.Trim();
            request.Message = !string.IsNullOrWhiteSpace(message) ? message.Trim()
                : isOpponent ? "Đội mình muốn nhận kèo giao lưu, liên hệ mình nhé!"
                : "Xin chào Đội trưởng, cho mình đăng ký 1 slot nhé!";
            request.Status = JoinRequestStatus.Pending;
            request.CreatedAt = DateTime.UtcNow;

            if (isOpponent)
            {
                request.TeamName = teamName!.Trim();
                if (request.TeamName.Length > 100) request.TeamName = request.TeamName[..100];
                request.TeamSize = teamSize!.Value; // đã kiểm tra bằng TeamSizeError ở trên
            }

            try
            {
                await _unitOfWork.CompleteAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            {
                // Bấm gửi nhiều lần cùng lúc: chỉ mục duy nhất (MatchPostId, UserId) giữ lại đúng 1 yêu cầu
                _unitOfWork.Context.ChangeTracker.Clear();
                return BackToDetail(matchPostId, alreadySent);
            }

            if (isOpponent)
            {
                await _notifications.NotifyUserAsync(post.CreatorId, $"Đội \"{request.TeamName}\" muốn nhận kèo \"{post.Title}\"",
                    $"{User.FindFirstValue("FullName") ?? "Đội trưởng"} · {request.TeamSize} người · {request.ContactPhone ?? "chưa có SĐT"}: {request.Message}",
                    $"/Teamwork/Detail/{post.Id}", "bi-shield", "orange");
                TempData["SuccessMessage"] = "Đã gửi lời nhận kèo! Đội trưởng bên kia sẽ xem và chốt đối, bạn sẽ nhận được thông báo.";
            }
            else
            {
                await _notifications.NotifyUserAsync(post.CreatorId, $"Có người xin vào kèo \"{post.Title}\"",
                    $"{User.FindFirstValue("FullName") ?? "Một người chơi"}{(string.IsNullOrWhiteSpace(preferredPosition) ? "" : $" (vị trí {preferredPosition})")}: {request.Message}",
                    $"/Teamwork/Detail/{post.Id}", "bi-person-plus", "blue");
                TempData["SuccessMessage"] = "Gửi yêu cầu tham gia thành công! Đội trưởng sẽ nhận được thông báo và duyệt slot của bạn.";
            }
            return RedirectToAction(nameof(Detail), new { id = matchPostId });
        }

        // 5. Duyệt Yêu Cầu Tham Gia (Dành cho Đội trưởng)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApproveRequest(int requestId, bool accept)
        {
            var request = await _unitOfWork.MatchJoinRequests.Query()
                .Include(r => r.User)
                .Include(r => r.MatchPost)
                    .ThenInclude(p => p!.JoinRequests)
                .Include(r => r.MatchPost)
                    .ThenInclude(p => p!.Creator)
                .Include(r => r.MatchPost)
                    .ThenInclude(p => p!.Booking)
                .FirstOrDefaultAsync(r => r.Id == requestId);

            if (request == null || request.MatchPost == null)
            {
                TempData["ErrorMessage"] = "Yêu cầu không hợp lệ.";
                return RedirectToAction(nameof(Index));
            }

            var currentUserId = GetCurrentUserId();
            if (request.MatchPost.CreatorId != currentUserId)
            {
                TempData["ErrorMessage"] = "Chỉ Đội trưởng tạo kèo mới có quyền duyệt thành viên.";
                return RedirectToAction(nameof(Detail), new { id = request.MatchPostId });
            }

            var post = request.MatchPost;

            // Kèo đã hủy / đã tới giờ đá: không nhận thêm người, thêm đội
            if (accept && post.AcceptBlockReason(VnTime.Now) is { } acceptBlock)
            {
                return BackToDetail(post.Id, acceptBlock);
            }

            if (post.IsOpponentSearch())
            {
                return await ReviewOpponentTeamAsync(request, accept);
            }

            if (request.Status == JoinRequestStatus.Accepted && !accept)
            {
                return await RemoveTeammateAsync(request);
            }

            // Chỉ duyệt yêu cầu đang chờ — tránh bấm 2 lần làm cộng slot 2 lần
            if (request.Status != JoinRequestStatus.Pending)
            {
                return BackToDetail(post.Id, "Yêu cầu này đã được xử lý trước đó.");
            }

            if (accept)
            {
                if (post.CurrentSlots >= post.TotalSlots)
                {
                    return BackToDetail(post.Id, "Kèo đã đủ số lượng thành viên, không thể nhận thêm.");
                }

                await using var tx = await _unitOfWork.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                if (await PlayerClashAsync(request) is { } clashMessage) return BackToDetail(post.Id, clashMessage);

                request.Status = JoinRequestStatus.Accepted;
                post.CurrentSlots += 1;
                if (post.CurrentSlots >= post.TotalSlots) post.Status = MatchPostStatus.Full;

                if (!await TrySaveAsync(post)) return BackToDetail(post.Id, StaleMessage);
                await tx.CommitAsync();
            }
            else
            {
                request.Status = JoinRequestStatus.Rejected;
                if (!await TrySaveAsync(post)) return BackToDetail(post.Id, StaleMessage);
            }

            TempData["SuccessMessage"] = accept ? "Đã chấp nhận thành viên vào đội!" : "Đã từ chối yêu cầu tham gia.";
            await _notifications.NotifyUserAsync(request.UserId,
                accept ? $"Bạn đã được nhận vào kèo \"{request.MatchPost.Title}\"" : $"Yêu cầu vào kèo \"{request.MatchPost.Title}\" bị từ chối",
                accept ? $"Hẹn gặp ngày {request.MatchPost.MatchDate:dd/MM} lúc {DACN.Services.BookingRules.Hm(request.MatchPost.StartTime)} tại {request.MatchPost.VenueName}. Liên hệ đội trưởng: {request.MatchPost.ContactPhone}."
                       : "Đội trưởng đã chọn đủ người phù hợp. Hãy thử tìm kèo khác nhé!",
                $"/Teamwork/Detail/{request.MatchPostId}", accept ? "bi-people-fill" : "bi-person-x", accept ? "green" : "slate");
            return RedirectToAction(nameof(Detail), new { id = request.MatchPostId });
        }

        /// <summary>
        /// Người xin vào đã có kèo khác trùng giờ (họ gửi nhiều nơi, nơi khác duyệt trước). Gọi trong transaction duyệt:
        /// khóa theo người chơi nên 2 đội trưởng duyệt cùng 1 người cùng lúc thì chỉ 1 bên nhận được.
        /// </summary>
        private async Task<string?> PlayerClashAsync(MatchJoinRequest request)
        {
            var post = request.MatchPost!;
            await AppLock.AcquireAsync(_unitOfWork.Context, PlayerLock(request.UserId));
            var clash = await MatchPostQueries.FindOverlapAsync(_unitOfWork.Context, request.UserId, post.MatchDate, post.StartTime, post.EndTime,
                excludePostId: post.Id, includeOwnPosts: true);
            return clash == null ? null
                : $"{request.User?.FullName ?? "Người chơi này"} đã có kèo khác trùng giờ nên không nhận được nữa. Bạn có thể từ chối yêu cầu này.";
        }

        /// <summary>Kèo Tìm đồng đội: đội trưởng cho một thành viên đã nhận rời đội → trả lại 1 chỗ và mở lại kèo nếu đang đủ người.</summary>
        private async Task<IActionResult> RemoveTeammateAsync(MatchJoinRequest request)
        {
            var post = request.MatchPost!;
            if (post.LineupLockReason(VnTime.Now) is { } locked) return BackToDetail(post.Id, locked);

            request.Status = JoinRequestStatus.Rejected;
            post.CurrentSlots = Math.Max(1, post.CurrentSlots - 1);
            if (post.Status == MatchPostStatus.Full && !post.IsCancelled()) post.Status = MatchPostStatus.Open;
            if (!await TrySaveAsync(post)) return BackToDetail(post.Id, StaleMessage);

            await _notifications.NotifyUserAsync(request.UserId, $"Bạn không còn trong kèo \"{post.Title}\"",
                $"Đội trưởng đã cập nhật danh sách trận ngày {post.MatchDate:dd/MM} lúc {BookingRules.Hm(post.StartTime)}. Hãy thử tìm kèo khác nhé!",
                $"/Teamwork/Detail/{post.Id}", "bi-person-x", "slate", sendEmail: true);
            TempData["SuccessMessage"] = $"Đã cho {request.User?.FullName ?? "thành viên"} rời đội. Kèo còn thiếu {Math.Max(0, post.TotalSlots - post.CurrentSlots)} người.";
            return RedirectToAction(nameof(Detail), new { id = post.Id });
        }

        /// <summary>
        /// Kèo Tìm đối: chủ kèo chốt đúng 1 đội. Chốt xong kèo chuyển sang Đã đủ và các đội còn chờ được báo từ chối.
        /// Gọi với accept=false trên đội đã chốt nghĩa là hủy chốt → mở lại kèo để nhận đội khác.
        /// </summary>
        private async Task<IActionResult> ReviewOpponentTeamAsync(MatchJoinRequest request, bool accept)
        {
            var post = request.MatchPost!;
            var teamName = request.TeamDisplayName();
            var when = $"ngày {post.MatchDate:dd/MM} lúc {BookingRules.Hm(post.StartTime)} tại {post.VenueName}";

            // Hủy chốt đội đã nhận (đội bên kia báo bận, không liên lạc được...)
            if (request.Status == JoinRequestStatus.Accepted && !accept)
            {
                if (post.LineupLockReason(VnTime.Now) is { } locked) return BackToDetail(post.Id, locked);
                request.Status = JoinRequestStatus.Rejected;
                if (post.Status == MatchPostStatus.Full) post.Status = MatchPostStatus.Open;
                if (!await TrySaveAsync(post)) return BackToDetail(post.Id, StaleMessage);
                await _notifications.NotifyUserAsync(request.UserId, $"Kèo \"{post.Title}\" đã hủy chốt với đội bạn",
                    $"Đội trưởng {post.HostTeamName()} đã hủy chốt trận {when}. Hãy tìm kèo khác nhé!",
                    $"/Teamwork/Detail/{post.Id}", "bi-x-circle", "slate");
                TempData["SuccessMessage"] = $"Đã hủy chốt với {teamName}. Kèo được mở lại để nhận đội khác.";
                return RedirectToAction(nameof(Detail), new { id = post.Id });
            }

            if (request.Status != JoinRequestStatus.Pending)
            {
                TempData["ErrorMessage"] = "Lời nhận kèo này đã được xử lý trước đó.";
                return RedirectToAction(nameof(Detail), new { id = post.Id });
            }

            if (!accept)
            {
                request.Status = JoinRequestStatus.Rejected;
                if (!await TrySaveAsync(post)) return BackToDetail(post.Id, StaleMessage);
                await _notifications.NotifyUserAsync(request.UserId, $"Kèo \"{post.Title}\" chưa phù hợp với đội bạn",
                    "Đội trưởng bên kia đã từ chối lời nhận kèo. Hãy thử tìm đối khác nhé!",
                    $"/Teamwork/Detail/{post.Id}", "bi-x-circle", "slate");
                TempData["SuccessMessage"] = $"Đã từ chối {teamName}.";
                return RedirectToAction(nameof(Detail), new { id = post.Id });
            }

            if (post.JoinRequests.Any(r => r.Status == JoinRequestStatus.Accepted && r.Id != request.Id))
            {
                TempData["ErrorMessage"] = "Kèo đã chốt đối rồi. Hãy hủy chốt đội hiện tại trước khi chọn đội khác.";
                return RedirectToAction(nameof(Detail), new { id = post.Id });
            }

            await using var tx = await _unitOfWork.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            if (await PlayerClashAsync(request) is { } clashMessage) return BackToDetail(post.Id, clashMessage);

            request.Status = JoinRequestStatus.Accepted;
            post.Status = MatchPostStatus.Full;
            var others = post.JoinRequests
                .Where(r => r.Id != request.Id && r.Status == JoinRequestStatus.Pending)
                .ToList();
            foreach (var r in others) r.Status = JoinRequestStatus.Rejected;
            if (!await TrySaveAsync(post)) return BackToDetail(post.Id, StaleMessage);
            await tx.CommitAsync();

            await _notifications.NotifyUserAsync(request.UserId, $"Đội bạn đã được chốt kèo \"{post.Title}\"",
                $"{teamName} gặp {post.HostTeamName()} {when}. Liên hệ đội trưởng: {post.ContactPhone}.",
                $"/Teamwork/Detail/{post.Id}", "bi-shield-check", "green");
            foreach (var r in others)
            {
                await _notifications.NotifyUserAsync(r.UserId, $"Kèo \"{post.Title}\" đã có đối",
                    "Đội trưởng đã chốt với một đội khác. Hãy thử tìm đối khác nhé!",
                    $"/Teamwork/Detail/{post.Id}", "bi-x-circle", "slate");
            }

            TempData["SuccessMessage"] = others.Count > 0
                ? $"Đã chốt đối với {teamName}! {others.Count} đội còn lại đã được báo kèo đã có đối."
                : $"Đã chốt đối với {teamName}!";
            return RedirectToAction(nameof(Detail), new { id = post.Id });
        }

        // 6. Quản Lý Kèo Của Tôi
        [HttpGet]
        public async Task<IActionResult> MyMatches()
        {
            var currentUserId = GetCurrentUserId();

            var myPosts = await _unitOfWork.MatchPosts.Query()
                .Include(p => p.SportType)
                .Include(p => p.Booking)
                .Include(p => p.JoinRequests)
                    .ThenInclude(r => r.User)
                .Where(p => p.CreatorId == currentUserId)
                .OrderByDescending(p => p.CreatedAt)
                .ToListAsync();

            var myJoinedRequests = await _unitOfWork.MatchJoinRequests.Query()
                .Include(r => r.User)
                .Include(r => r.MatchPost)
                    .ThenInclude(p => p!.SportType)
                .Include(r => r.MatchPost)
                    .ThenInclude(p => p!.Creator)
                .Include(r => r.MatchPost)
                    .ThenInclude(p => p!.Booking)
                .Where(r => r.UserId == currentUserId)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            var vm = new MyMatchesViewModel
            {
                MyCreatedPosts = myPosts,
                MyJoinedRequests = myJoinedRequests
            };

            return View(vm);
        }

        // 7. Đổi trạng thái bài đăng Kèo (Đóng / Mở tuyển thêm)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TogglePostStatus(int id)
        {
            var post = await _unitOfWork.MatchPosts.Query()
                .Include(p => p.Booking)
                .FirstOrDefaultAsync(p => p.Id == id);
            if (post == null)
            {
                TempData["ErrorMessage"] = "Kèo không tồn tại.";
                return RedirectToAction(nameof(MyMatches));
            }

            var currentUserId = GetCurrentUserId();
            if (post.CreatorId != currentUserId)
            {
                TempData["ErrorMessage"] = "Bạn không có quyền quản lý kèo này.";
                return RedirectToAction(nameof(Detail), new { id });
            }

            // Kèo đã hủy theo đơn đặt sân / đã tới giờ đá thì không được mở lại
            var blockReason = post.ToggleStatusBlockReason(VnTime.Now);
            if (blockReason != null)
            {
                TempData["ErrorMessage"] = blockReason;
                return RedirectToAction(nameof(Detail), new { id });
            }

            post.Status = post.Status == MatchPostStatus.Open ? MatchPostStatus.Full : MatchPostStatus.Open;
            if (!await TrySaveAsync(post)) return BackToDetail(id, StaleMessage);

            TempData["SuccessMessage"] = post.IsOpponentSearch()
                ? $"Đã cập nhật trạng thái kèo sang: [{(post.Status == MatchPostStatus.Open ? "Đang nhận đối" : "Tạm ngừng nhận đối")}]"
                : $"Đã cập nhật trạng thái kèo sang: [{(post.Status == MatchPostStatus.Open ? "Đang mở tuyển" : "Đã chốt danh sách")}]";
            return RedirectToAction(nameof(Detail), new { id });
        }

        // 8. Hủy yêu cầu xin gia nhập kèo
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelRequest(int requestId)
        {
            var request = await _unitOfWork.MatchJoinRequests.Query()
                .Include(r => r.MatchPost)
                .FirstOrDefaultAsync(r => r.Id == requestId);
            if (request == null)
            {
                TempData["ErrorMessage"] = "Yêu cầu không tồn tại.";
                return RedirectToAction(nameof(MyMatches));
            }

            var currentUserId = GetCurrentUserId();
            if (request.UserId != currentUserId)
            {
                TempData["ErrorMessage"] = "Bạn không có quyền hủy yêu cầu này.";
                return RedirectToAction(nameof(MyMatches));
            }

            var post = request.MatchPost;
            bool isOpponent = post?.IsOpponentSearch() == true;
            bool wasAccepted = request.Status == JoinRequestStatus.Accepted;
            bool acceptedTeamLeft = isOpponent && wasAccepted;

            if (request.Status == JoinRequestStatus.Rejected)
            {
                // Không cho xóa rồi gửi lại: đội trưởng đã từ chối thì kết quả được giữ nguyên
                TempData["ErrorMessage"] = "Yêu cầu này đã được đội trưởng xử lý nên không hủy được nữa.";
                return RedirectToAction(nameof(MyMatches));
            }

            if (wasAccepted && post?.LineupLockReason(VnTime.Now) is { } locked)
            {
                TempData["ErrorMessage"] = locked;
                return RedirectToAction(nameof(MyMatches));
            }

            if (acceptedTeamLeft)
            {
                // Kèo Tìm đối: đội đã được chốt mà rút lui → mở lại kèo để nhận đội khác
                if (post!.Status == MatchPostStatus.Full) post.Status = MatchPostStatus.Open;
            }
            // Thành viên đã được nhận mà rút lui -> trả lại 1 slot cho kèo
            else if (request.Status == JoinRequestStatus.Accepted && post != null)
            {
                post.CurrentSlots = Math.Max(1, post.CurrentSlots - 1);
                if (post.Status == MatchPostStatus.Full && post.CurrentSlots < post.TotalSlots)
                {
                    post.Status = MatchPostStatus.Open;
                }
            }

            _unitOfWork.MatchJoinRequests.Remove(request);
            if (!await TrySaveAsync(post))
            {
                TempData["ErrorMessage"] = StaleMessage;
                return RedirectToAction(nameof(MyMatches));
            }

            if (wasAccepted && !isOpponent)
            {
                await _notifications.NotifyUserAsync(post!.CreatorId, $"Một thành viên đã rút khỏi kèo \"{post.Title}\"",
                    $"{User.FindFirstValue("FullName") ?? "Thành viên"} không tham gia nữa. Kèo còn thiếu {Math.Max(0, post.TotalSlots - post.CurrentSlots)} người.",
                    $"/Teamwork/Detail/{post.Id}", "bi-person-dash", "amber");
            }
            if (acceptedTeamLeft)
            {
                await _notifications.NotifyUserAsync(post!.CreatorId, $"Đội \"{request.TeamName ?? "đối thủ"}\" đã rút khỏi kèo",
                    $"Kèo \"{post.Title}\" đã được mở lại để nhận đội khác.",
                    $"/Teamwork/Detail/{post.Id}", "bi-shield-exclamation", "amber");
            }

            TempData["SuccessMessage"] = isOpponent
                ? "Đã rút lời nhận kèo của đội bạn."
                : "Đã hủy yêu cầu tham gia kèo thành công.";
            return RedirectToAction(nameof(MyMatches));
        }

        // 9. Xóa bài đăng kèo (Dành cho Đội trưởng)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePost(int id)
        {
            var post = await _unitOfWork.MatchPosts.Query()
                .Include(p => p.Booking)
                .Include(p => p.JoinRequests)
                .FirstOrDefaultAsync(p => p.Id == id);
            if (post == null)
            {
                TempData["ErrorMessage"] = "Kèo không tồn tại.";
                return RedirectToAction(nameof(MyMatches));
            }

            var currentUserId = GetCurrentUserId();
            if (post.CreatorId != currentUserId)
            {
                TempData["ErrorMessage"] = "Chỉ Đội trưởng tạo kèo mới có quyền xóa bài đăng này.";
                return RedirectToAction(nameof(MyMatches));
            }

            // Trận chưa diễn ra: báo cho người đã xin / đã được nhận, không để họ vẫn tới sân
            var playerIds = !post.IsCancelled() && post.StartsAt() > VnTime.Now
                ? post.JoinRequests.Where(r => r.Status != JoinRequestStatus.Rejected).Select(r => r.UserId).Distinct().ToList()
                : new List<string>();

            _unitOfWork.MatchPosts.Remove(post);
            try
            {
                await _unitOfWork.CompleteAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                _unitOfWork.Context.ChangeTracker.Clear();
                TempData["ErrorMessage"] = StaleMessage;
                return RedirectToAction(nameof(MyMatches));
            }

            foreach (var userId in playerIds)
            {
                await _notifications.NotifyUserAsync(userId, $"Kèo \"{post.Title}\" đã bị hủy",
                    $"Đội trưởng đã xóa kèo ngày {post.MatchDate:dd/MM} lúc {BookingRules.Hm(post.StartTime)} tại {post.VenueName}. Hãy thử tìm kèo khác nhé!",
                    "/Teamwork", "bi-calendar-x", "red", sendEmail: true);
            }

            TempData["SuccessMessage"] = playerIds.Count > 0
                ? $"Đã xóa bài đăng và báo cho {playerIds.Count} người đã đăng ký."
                : "Đã xóa bài đăng tìm kèo thành công.";
            return RedirectToAction(nameof(MyMatches));
        }
    }
}
