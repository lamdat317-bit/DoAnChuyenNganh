namespace DACN.Models.Enums
{
    /// <summary>Trạng thái kiểm duyệt cụm sân của Chủ sân trước khi hiển thị công khai.</summary>
    public enum FacilityApprovalStatus
    {
        Pending = 0,   // Chờ Chủ sân duyệt (cụm sân do Quản lý sân thêm; Hệ thống › Duyệt cụm sân)
        Approved = 1,  // Đã duyệt - hiển thị cho khách đặt
        Rejected = 2   // Bị từ chối / đang ẩn khỏi khách
    }
}
