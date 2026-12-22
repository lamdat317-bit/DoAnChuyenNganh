using System;
using DACN.Models;
using DACN.Models.Enums;

namespace DACN.Services
{
    /// <summary>
    /// Quy ước cho kèo Tìm đối (đội gặp đội):
    /// CurrentSlots = số người đội chủ kèo, TotalSlots = tổng người hai đội (vd 7 đấu 7 → 7 / 14).
    /// Mỗi yêu cầu tham gia là một đội; chủ kèo chốt đúng 1 đội thì kèo chuyển sang Đã đủ (Full).
    /// </summary>
    public static class MatchTeams
    {
        /// <summary>
        /// Số người mỗi đội điền sẵn khi đăng kèo: bóng đá theo loại sân đã đặt (không rõ thì 7), các môn dùng vợt là đánh đôi.
        /// </summary>
        public static int DefaultPlayersPerTeam(string? sportName, string? courtType = null)
        {
            if (sportName?.Contains("bóng đá", StringComparison.OrdinalIgnoreCase) != true) return 2;
            var size = System.Text.RegularExpressions.Regex.Match(courtType ?? "", @"\d+");
            return size.Success && int.TryParse(size.Value, out var n) && n is >= 3 and <= MaxPlayersPerTeam ? n : 7;
        }

        /// <summary>Tiền mỗi người khi chia đều tiền sân cho cả trận, làm tròn lên hàng nghìn để không thiếu tiền sân.</summary>
        public static decimal CostPerPerson(decimal total, int players) =>
            players <= 0 ? 0 : Math.Ceiling(total / players / 1000m) * 1000m;

        /// <summary>Số người mỗi đội tối đa của kèo Tìm đối (tổng hai đội không quá 50).</summary>
        public const int MaxPlayersPerTeam = 25;

        public static bool IsOpponentSearch(this MatchPost p) => p.PostType == MatchPostType.FindOpponent;

        /// <summary>Số người đội khách mà chủ kèo mong muốn.</summary>
        public static int OpponentSize(this MatchPost p) => Math.Max(1, p.TotalSlots - p.CurrentSlots);

        /// <summary>
        /// Số người đội khách được lệch so với yêu cầu của chủ kèo: đội từ 5 người trở lên (bóng đá) thiếu / thừa 1 người
        /// vẫn đá được; đội nhỏ (cầu lông đôi, pickleball đôi...) phải đúng số người.
        /// </summary>
        public static int TeamSizeTolerance(int size) => size >= 5 ? 1 : 0;

        /// <summary>Lỗi số người của đội xin nhận kèo Tìm đối; null nếu hợp lệ.</summary>
        public static string? TeamSizeError(this MatchPost p, int? teamSize)
        {
            if (teamSize is null or < 1) return "Vui lòng nhập số người của đội bạn.";
            if (teamSize > MaxPlayersPerTeam) return $"Mỗi đội tối đa {MaxPlayersPerTeam} người.";
            int need = p.OpponentSize();
            int tolerance = TeamSizeTolerance(need);
            if (Math.Abs(teamSize.Value - need) <= tolerance) return null;
            return tolerance == 0
                ? $"Kèo này đá {Format(p.CurrentSlots, need)}: đội bạn cần đúng {need} người."
                : $"Kèo này đá {Format(p.CurrentSlots, need)}: đội bạn cần từ {need - tolerance} đến {need + tolerance} người.";
        }

        /// <summary>Chuỗi đội hình kiểu "7 đấu 7".</summary>
        public static string Format(int homeSize, int awaySize) => $"{homeSize} đấu {awaySize}";

        public static string HostTeamName(string? teamName, string? captainName) =>
            !string.IsNullOrWhiteSpace(teamName) ? teamName : $"Đội của {captainName ?? "đội trưởng"}";

        public static string HostTeamName(this MatchPost p) => HostTeamName(p.TeamName, p.Creator?.FullName);

        public static string TeamDisplayName(this MatchJoinRequest r) =>
            !string.IsNullOrWhiteSpace(r.TeamName) ? r.TeamName : $"Đội của {r.User?.FullName ?? "người chơi"}";

        /// <summary>Kèo đã bị hủy: tự hủy theo đơn đặt sân, hoặc đơn đặt sân gắn với kèo đã bị hủy.</summary>
        public static bool IsCancelled(this MatchPost p) =>
            p.Status == MatchPostStatus.Cancelled || p.Booking?.Status == BookingStatus.Cancelled;

        /// <summary>Thời điểm bắt đầu trận (giờ địa phương).</summary>
        public static DateTime StartsAt(this MatchPost p) => p.MatchDate.ToDateTime(TimeOnly.MinValue) + p.StartTime;

        /// <summary>Thời điểm kết thúc trận (giờ địa phương).</summary>
        public static DateTime EndsAt(this MatchPost p) => p.MatchDate.ToDateTime(TimeOnly.MinValue) + p.EndTime;

        /// <summary>Trận đã qua giờ kết thúc (job nền chuyển trạng thái trễ vài giây nên xét cả giờ).</summary>
        public static bool IsFinished(this MatchPost p, DateTime nowLocal) =>
            !p.IsCancelled() && (p.Status == MatchPostStatus.Completed || p.EndsAt() <= nowLocal);

        /// <summary>
        /// Lý do đội trưởng KHÔNG được nhận thêm người / chốt đội; null nếu được.
        /// </summary>
        public static string? AcceptBlockReason(this MatchPost p, DateTime nowLocal)
        {
            if (p.IsCancelled())
                return "Kèo này đã bị hủy vì đơn đặt sân đã hủy nên không thể nhận thêm người.";
            if (p.StartsAt() <= nowLocal)
                return "Kèo đã tới giờ thi đấu nên không thể nhận thêm người.";
            return null;
        }

        /// <summary>Lý do KHÔNG được thay đổi danh sách đã chốt (cho rời đội, hủy chốt, tự rút lui); null nếu được.</summary>
        public static string? LineupLockReason(this MatchPost p, DateTime nowLocal) =>
            p.StartsAt() <= nowLocal ? "Kèo đã tới giờ thi đấu nên không thể thay đổi danh sách đã chốt." : null;

        /// <summary>
        /// Lý do đội trưởng KHÔNG được bấm Đóng / Mở lại kèo; null nếu được phép.
        /// - Kèo đã hủy (đơn đặt sân bị hủy) thì không mở lại được: không còn sân để chơi.
        /// - Kèo đã tới giờ thi đấu thì không mở lại để nhận thêm người.
        /// </summary>
        public static string? ToggleStatusBlockReason(this MatchPost p, DateTime nowLocal)
        {
            if (p.IsCancelled())
                return "Kèo này đã bị hủy vì đơn đặt sân đã hủy nên không thể mở lại. Hãy đặt sân mới rồi tạo kèo khác.";
            if (p.Status != MatchPostStatus.Open && p.StartsAt() <= nowLocal)
                return "Kèo đã tới giờ thi đấu nên không thể mở lại để nhận thêm người.";
            return null;
        }

        /// <summary>
        /// Lỗi thời gian bắt đầu khi đăng kèo mới; null nếu hợp lệ.
        /// Trả về cả tên ô bị lỗi (MatchDate / StartTime) để form hiện lỗi đúng chỗ.
        /// Kèo đăng cho hôm nay mà giờ bắt đầu đã qua sẽ không hiện ở sảnh và không ai xin vào được.
        /// </summary>
        public static (string Field, string Message)? NewPostStartError(DateOnly matchDate, TimeSpan startTime, DateTime nowLocal)
        {
            if (matchDate < DateOnly.FromDateTime(nowLocal))
                return ("MatchDate", "Ngày thi đấu không được ở quá khứ.");
            if (matchDate.ToDateTime(TimeOnly.MinValue) + startTime <= nowLocal)
                return ("StartTime", $"Giờ bắt đầu {BookingRules.Hm(startTime)} hôm nay đã qua (bây giờ là {nowLocal:HH:mm}). Vui lòng chọn giờ muộn hơn hoặc ngày khác.");
            return null;
        }
    }
}
