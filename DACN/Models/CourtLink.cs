using System.ComponentModel.DataAnnotations.Schema;

namespace DACN.Models
{
    /// <summary>
    /// Hai sân con dùng chung mặt sân (vd sân 7 người ghép từ 2 sân 5 người): một sân có đơn hoặc bảo trì
    /// thì sân kia không đặt được cùng giờ. Mỗi cặp chỉ lưu 1 dòng, CourtId luôn nhỏ hơn LinkedCourtId.
    /// </summary>
    [Table("CourtLinks")]
    public class CourtLink
    {
        public int CourtId { get; set; }
        public virtual Court? Court { get; set; }

        public int LinkedCourtId { get; set; }
        public virtual Court? LinkedCourt { get; set; }

        public static CourtLink Between(int a, int b) =>
            new() { CourtId = System.Math.Min(a, b), LinkedCourtId = System.Math.Max(a, b) };
    }
}
