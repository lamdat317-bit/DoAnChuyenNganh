using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using Microsoft.EntityFrameworkCore;

namespace DACN.Services
{
    /// <summary>
    /// Các sân con dùng chung mặt sân (bảng CourtLinks). Mọi nơi kiểm tra sân trống phải hỏi qua đây:
    /// sân 7 ghép từ 2 sân 5 thì đơn / lịch bảo trì của sân này cũng khóa sân kia.
    /// Chỉ tính các cặp được khai báo trực tiếp: 2 sân 5 cùng ghép vào 1 sân 7 vẫn đặt song song được.
    /// </summary>
    public sealed class SharedCourtMap
    {
        public static readonly SharedCourtMap Empty = new(Array.Empty<CourtLink>());

        private readonly Dictionary<int, HashSet<int>> _shared = new();

        public SharedCourtMap(IEnumerable<CourtLink> links)
        {
            foreach (var l in links)
            {
                Add(l.CourtId, l.LinkedCourtId);
                Add(l.LinkedCourtId, l.CourtId);
            }
        }

        private void Add(int courtId, int other)
        {
            if (!_shared.TryGetValue(courtId, out var set)) _shared[courtId] = set = new HashSet<int>();
            set.Add(other);
        }

        /// <summary>Các sân khác dùng chung mặt sân với sân này.</summary>
        public IReadOnlyCollection<int> SharedWith(int courtId) =>
            _shared.TryGetValue(courtId, out var set) ? set : Array.Empty<int>();

        /// <summary>Hai sân không thể dùng cùng lúc: cùng 1 sân, hoặc 2 sân dùng chung mặt sân.</summary>
        public bool SameGround(int courtA, int courtB) => courtA == courtB || SharedWith(courtA).Contains(courtB);

        /// <summary>Danh sách sân kèm mọi sân dùng chung mặt sân với chúng.</summary>
        public List<int> Expand(IEnumerable<int> courtIds) =>
            courtIds.SelectMany(id => SharedWith(id).Append(id)).Distinct().ToList();

        public static async Task<SharedCourtMap> LoadAsync(ApplicationDbContext db, int facilityId) =>
            new(await db.CourtLinks.AsNoTracking().Where(l => l.Court!.FacilityId == facilityId).ToListAsync());
    }

    /// <summary>Đơn đang chiếm khung giờ. Sân của đơn có thể là sân khác dùng chung mặt sân với sân đang hỏi.</summary>
    public sealed record SlotConflict(int BookingId, int CourtId, string CourtName);
}
