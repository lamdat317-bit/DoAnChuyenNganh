using System;
using System.Collections.Generic;
using System.Linq;
using DACN.Models;
using DACN.Models.Enums;

namespace DACN.Services
{
    /// <summary>
    /// Hồ sơ chơi của một người, suy ra từ lịch sử trên hệ thống (đơn đặt sân, kèo đã tạo, kèo đã được nhận):
    /// môn hay chơi, khu vực hay đặt sân, khung giờ hay chơi, trình độ hay đăng ký.
    /// </summary>
    public sealed record MatchProfile(
        int? SportTypeId,
        string? SportName,
        int? CityId,
        string? CityName,
        int? PreferredHour,
        MatchSkillLevel SkillLevel,
        int HistoryCount)
    {
        public static readonly MatchProfile Empty = new(null, null, null, null, null, MatchSkillLevel.All, 0);

        /// <summary>Đã có lịch sử để cá nhân hóa gợi ý (chưa có thì gợi ý kèo sắp diễn ra, ưu tiên kèo đã có sân).</summary>
        public bool HasHistory => HistoryCount > 0;
    }

    /// <summary>Một kèo được gợi ý, kèm điểm phù hợp và lý do (hiện cho người dùng thấy vì sao được gợi ý).</summary>
    public sealed record MatchSuggestion(MatchPost Post, int Score, IReadOnlyList<string> Reasons);

    /// <summary>
    /// Thuật toán ghép kèo: lọc cứng rồi chấm điểm các kèo đang mở theo hồ sơ chơi của người dùng.
    /// <para>Lọc cứng (loại hẳn):</para>
    /// <list type="bullet">
    /// <item>Khác môn người dùng hay chơi (khi đã biết môn).</item>
    /// <item>Lệch trình độ từ 2 bậc trở lên (vd Mới chơi gặp Khá – bán chuyên).</item>
    /// </list>
    /// <para>Chấm điểm (tối đa 100):</para>
    /// <list type="bullet">
    /// <item>Đúng môn hay chơi: +40.</item>
    /// <item>Trình độ: đúng bậc +25, kèo nhận mọi trình độ +15, lệch 1 bậc +10.</item>
    /// <item>Cùng tỉnh / thành hay đặt sân: +20.</item>
    /// <item>Giờ bắt đầu cách khung giờ hay chơi không quá 1 tiếng: +10.</item>
    /// <item>Kèo gắn đơn đặt sân trên hệ thống (chắc chắn có sân): +5.</item>
    /// </list>
    /// Cùng điểm thì kèo diễn ra sớm hơn đứng trước. Hàm thuần, không truy cập database, nên kiểm thử được.
    /// </summary>
    public static class MatchSuggester
    {
        public const int SportScore = 40;
        public const int ExactSkillScore = 25;
        public const int OpenSkillScore = 15;
        public const int NearSkillScore = 10;
        public const int CityScore = 20;
        public const int HourScore = 10;
        public const int HasCourtScore = 5;

        /// <summary>Số kèo gợi ý mặc định.</summary>
        public const int DefaultTake = 6;

        /// <summary>Hai trình độ chơi được với nhau: một bên là "Mọi trình độ", hoặc lệch không quá 1 bậc.</summary>
        public static bool SkillCompatible(MatchSkillLevel post, MatchSkillLevel me) =>
            post == MatchSkillLevel.All || me == MatchSkillLevel.All || Math.Abs((int)post - (int)me) <= 1;

        /// <summary>Kèo có qua được bước lọc cứng không.</summary>
        public static bool Eligible(MatchPost post, MatchProfile me) =>
            (me.SportTypeId == null || post.SportTypeId == me.SportTypeId)
            && SkillCompatible(post.SkillLevel, me.SkillLevel);

        /// <summary>Chấm điểm một kèo (giả định kèo đã qua <see cref="Eligible"/>).</summary>
        public static MatchSuggestion Score(MatchPost post, MatchProfile me)
        {
            int score = 0;
            var reasons = new List<string>();

            if (me.SportTypeId != null && post.SportTypeId == me.SportTypeId)
            {
                score += SportScore;
                reasons.Add($"Đúng môn bạn hay chơi{(string.IsNullOrEmpty(me.SportName) ? "" : $" ({me.SportName})")}");
            }

            if (me.SkillLevel != MatchSkillLevel.All)
            {
                if (post.SkillLevel == me.SkillLevel) { score += ExactSkillScore; reasons.Add("Đúng trình độ của bạn"); }
                else if (post.SkillLevel == MatchSkillLevel.All) { score += OpenSkillScore; reasons.Add("Kèo nhận mọi trình độ"); }
                else if (Math.Abs((int)post.SkillLevel - (int)me.SkillLevel) == 1) { score += NearSkillScore; reasons.Add("Trình độ gần với bạn"); }
            }

            if (me.CityId != null && post.Facility?.CityId == me.CityId)
            {
                score += CityScore;
                reasons.Add($"Cùng khu vực{(string.IsNullOrEmpty(me.CityName) ? "" : $" {me.CityName}")}");
            }

            if (me.PreferredHour != null && Math.Abs(post.StartTime.TotalHours - me.PreferredHour.Value) <= 1)
            {
                score += HourScore;
                reasons.Add($"Gần khung giờ bạn hay chơi (~{me.PreferredHour}h)");
            }

            if (post.BookingId != null)
            {
                score += HasCourtScore;
                reasons.Add("Đã có sân đặt trên hệ thống");
            }

            return new MatchSuggestion(post, score, reasons);
        }

        /// <summary>Lọc, chấm điểm và lấy <paramref name="take"/> kèo phù hợp nhất.</summary>
        public static List<MatchSuggestion> Rank(IEnumerable<MatchPost> candidates, MatchProfile me, int take = DefaultTake) =>
            candidates
                .Where(p => Eligible(p, me))
                .Select(p => Score(p, me))
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.Post.StartsAt())
                .ThenBy(s => s.Post.Id)
                .Take(take)
                .ToList();

        /// <summary>Giá trị xuất hiện nhiều nhất; hòa thì lấy giá trị gặp trước (danh sách xếp mới nhất trước).</summary>
        public static T? Mode<T>(IEnumerable<T> values) where T : struct =>
            values
                .Select((v, i) => (v, i))
                .GroupBy(x => x.v)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Min(x => x.i))
                .Select(g => (T?)g.Key)
                .FirstOrDefault();
    }
}
