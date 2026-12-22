using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using DACN.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    /// <summary>
    /// Hạng thành viên: xếp theo số tiền khách thực trả cho các đơn tự đặt online trong 12 tháng gần nhất.
    /// Chỉ tính đơn đã ở trạng thái cuối (đã chơi xong, hoặc đã hủy thì chỉ tính phần tiền không được hoàn):
    /// đơn đã trả tiền nhưng chưa chơi vẫn còn hủy được để lấy lại tiền. Nếu tính ngay, khách trả trước thật nhiều,
    /// lên hạng, đặt các đơn mới được giảm giá rồi hủy các đơn cũ là được giảm giá mà không tốn đồng nào.
    /// Hạng càng cao thì tiền sân càng được giảm (không giảm tiền dịch vụ thêm), tự áp dụng khi đặt sân.
    /// Tính theo 12 tháng trượt (không reset ngày 1/1): ngừng chơi lâu thì hạng tự hạ.
    /// </summary>
    public static class MembershipPolicy
    {
        /// <summary>Khoảng thời gian tính chi tiêu: 365 ngày gần nhất.</summary>
        public const int WindowDays = 365;

        /// <summary>Chi tiêu 12 tháng từ ngần này trở lên: hạng Bạc.</summary>
        public const long SilverThreshold = 2_000_000;
        /// <summary>Chi tiêu 12 tháng từ ngần này trở lên: hạng Vàng.</summary>
        public const long GoldThreshold = 5_000_000;

        public const int SilverDiscountPercent = 5;
        public const int GoldDiscountPercent = 10;

        /// <summary>Các hạng theo thứ tự từ thấp lên cao (để hiện bảng quyền lợi).</summary>
        public static readonly VipTier[] Tiers = { VipTier.Standard, VipTier.Silver, VipTier.Gold };

        public static VipTier TierFor(decimal spent) =>
            spent >= GoldThreshold ? VipTier.Gold
            : spent >= SilverThreshold ? VipTier.Silver
            : VipTier.Standard;

        public static int DiscountPercent(VipTier tier) => tier switch
        {
            VipTier.Gold => GoldDiscountPercent,
            VipTier.Silver => SilverDiscountPercent,
            _ => 0
        };

        /// <summary>Số tiền sân được giảm, làm tròn xuống tới đồng (tiền luôn là số đồng chẵn).</summary>
        public static decimal DiscountFor(VipTier tier, decimal courtAmount) =>
            courtAmount <= 0 ? 0 : Math.Floor(courtAmount * DiscountPercent(tier) / 100m);

        /// <summary>Mức chi tiêu 12 tháng cần có để đạt hạng.</summary>
        public static long Threshold(VipTier tier) => tier switch
        {
            VipTier.Gold => GoldThreshold,
            VipTier.Silver => SilverThreshold,
            _ => 0
        };

        public static VipTier? NextTier(VipTier tier) => tier switch
        {
            VipTier.Standard => VipTier.Silver,
            VipTier.Silver => VipTier.Gold,
            _ => null
        };

        public static string Label(VipTier tier) => tier switch
        {
            VipTier.Gold => "Vàng",
            VipTier.Silver => "Bạc",
            _ => "Thường"
        };

        /// <summary>Lớp CSS của huy hiệu hạng (.vip-badge.xxx).</summary>
        public static string CssClass(VipTier tier) => tier switch
        {
            VipTier.Gold => "gold",
            VipTier.Silver => "silver",
            _ => "standard"
        };

        public static DateTime WindowStartUtc(DateTime nowUtc) => nowUtc.AddDays(-WindowDays);

        /// <summary>
        /// Số tiền khách thực trả cho 1 đơn, đã trừ phần được hoàn (cùng cách tính doanh thu của chủ sân).
        /// Đơn đặt tại quầy không tính vì đứng tên người nhập đơn, không phải khách.
        /// </summary>
        public static decimal SpentOn(Booking b) => b.IsCounterBooking || !IsFinal(b) ? 0 : BookingRules.RevenueOf(b);

        /// <summary>
        /// Đơn đã ở trạng thái cuối, không còn đổi được số tiền: Hoàn thành (đã chơi, hoặc khách không đến nhưng đã trả tiền)
        /// hoặc Đã hủy. Đơn Chờ thanh toán / Đã xác nhận chưa được tính vì khách còn tự hủy để lấy lại tiền.
        /// </summary>
        public static bool IsFinal(Booking b) => b.Status is BookingStatus.Completed or BookingStatus.Cancelled;

        /// <summary>Hạng của khách từ danh sách đơn của họ: chỉ cộng đơn đã ở trạng thái cuối, thanh toán trong 12 tháng gần nhất.</summary>
        public static MemberStatus StatusFrom(IEnumerable<Booking> bookings, DateTime nowUtc)
        {
            var since = WindowStartUtc(nowUtc);
            var spent = bookings.Where(b => (b.PaidAt ?? b.CreatedAt) >= since).Sum(SpentOn);
            return new MemberStatus(TierFor(spent), spent);
        }
    }

    /// <summary>Hạng hiện tại của 1 khách và tiến độ lên hạng tiếp theo.</summary>
    public sealed record MemberStatus(VipTier Tier, decimal Spent)
    {
        public static readonly MemberStatus None = new(VipTier.Standard, 0);

        public int DiscountPercent => MembershipPolicy.DiscountPercent(Tier);
        public string Label => MembershipPolicy.Label(Tier);
        public string CssClass => MembershipPolicy.CssClass(Tier);
        public VipTier? NextTier => MembershipPolicy.NextTier(Tier);

        /// <summary>Còn phải chi thêm bao nhiêu để lên hạng tiếp theo (null: đã ở hạng cao nhất).</summary>
        public decimal? RemainingToNext => NextTier is { } next ? Math.Max(0, MembershipPolicy.Threshold(next) - Spent) : null;

        /// <summary>Phần trăm tiến độ tới hạng tiếp theo, 0–100.</summary>
        public int ProgressPercent => NextTier is { } next
            ? (int)Math.Clamp(Spent * 100 / MembershipPolicy.Threshold(next), 0, 100)
            : 100;
    }

    public static class Membership
    {
        /// <summary>
        /// Báo cho khách khi các đơn vừa Hoàn thành đưa họ lên hạng mới. Gọi sau khi đã lưu trạng thái Hoàn thành:
        /// tiền chỉ tính vào hạng ở thời điểm đó, không phải lúc thanh toán. Hạng trước đó tính bằng cách bớt chính các đơn này ra.
        /// </summary>
        public static async Task NotifyTierUpAsync(ApplicationDbContext db, INotificationService notifications, IEnumerable<Booking> completed, DateTime nowUtc)
        {
            foreach (var byCustomer in completed.Where(b => !b.IsCounterBooking).GroupBy(b => b.CustomerId))
            {
                var added = byCustomer.Sum(MembershipPolicy.SpentOn);
                if (added <= 0) continue;
                var after = await GetStatusAsync(db, byCustomer.Key, nowUtc);
                if (after.Tier <= MembershipPolicy.TierFor(after.Spent - added)) continue;
                await notifications.NotifyUserAsync(byCustomer.Key, $"Bạn đã lên hạng {after.Label}",
                    $"Chi tiêu 12 tháng gần nhất đạt {after.Spent:N0}đ. Bạn được giảm {after.DiscountPercent}% tiền sân từ lần đặt sau.",
                    "/Account/Profile", "bi-gem", "green", sendEmail: true);
            }
        }

        /// <summary>Đọc hạng hiện tại của khách từ các đơn họ tự đặt online.</summary>
        public static async Task<MemberStatus> GetStatusAsync(ApplicationDbContext db, string? userId, DateTime nowUtc)
        {
            if (string.IsNullOrEmpty(userId)) return MemberStatus.None;
            var since = MembershipPolicy.WindowStartUtc(nowUtc);
            var bookings = await db.Bookings.AsNoTracking()
                .Where(b => b.CustomerId == userId && !b.IsCounterBooking
                    && b.PaymentStatus != PaymentStatus.Unpaid
                    && (b.Status == BookingStatus.Completed || b.Status == BookingStatus.Cancelled) // xem MembershipPolicy.IsFinal
                    && (b.PaidAt ?? b.CreatedAt) >= since)
                .Select(b => new Booking
                {
                    TotalAmount = b.TotalAmount,
                    Status = b.Status,
                    PaymentStatus = b.PaymentStatus,
                    RefundAmount = b.RefundAmount,
                    PaidAt = b.PaidAt,
                    CreatedAt = b.CreatedAt
                })
                .ToListAsync();
            return MembershipPolicy.StatusFrom(bookings, nowUtc);
        }
    }
}
