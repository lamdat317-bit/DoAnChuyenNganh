namespace DACN.Models.Enums
{
    public enum MatchPostStatus
    {
        Open = 1,       // Đang tìm kiếm / Tuyển thành viên
        Full = 2,       // Đã đủ người
        Completed = 3,  // Đã qua giờ kết thúc (job nền tự chuyển)
        Cancelled = 4   // Đã hủy kèo
    }
}
