namespace DACN.Models.Enums
{
    /// <summary>
    /// 3 vai trò của hệ thống. Giá trị số được lưu trong cột AspNetUsers.Role.
    /// (Trước đây: 2 = Chủ sân từng cụm, 3 = Admin; migration SplitOwnerManagerRoles đã chuyển dữ liệu cũ sang mô hình mới.)
    /// </summary>
    public enum UserRole
    {
        /// <summary>Khách hàng: đặt sân, thanh toán, ghép đội.</summary>
        Customer = 1,

        /// <summary>
        /// Quản lý sân: nhân viên do Chủ sân giao phụ trách một hoặc nhiều cụm sân (bảng FacilityStaffs).
        /// Vận hành hằng ngày, sửa giá / sân con / dịch vụ / ảnh, trả lời đánh giá.
        /// Không xem thống kê doanh thu, không xử lý hoàn tiền, không tạo / sửa / xóa cụm sân.
        /// </summary>
        FacilityManager = 2,

        /// <summary>Chủ sân: cấp cao nhất, toàn quyền tất cả cụm sân, tài khoản, ví và cấu hình hệ thống.</summary>
        Owner = 3
    }
}
