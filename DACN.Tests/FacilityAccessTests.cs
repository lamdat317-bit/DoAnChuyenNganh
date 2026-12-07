using DACN.Models;
using DACN.Models.Enums;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Phân quyền 3 vai trò: Chủ sân thấy mọi cụm sân, Quản lý sân chỉ thấy cụm sân được giao, Khách hàng không vận hành cụm sân nào.</summary>
public class FacilityAccessTests
{
    private static IQueryable<Facility> Facilities()
    {
        var a = new Facility { Id = 1, Name = "Sân A", OwnerId = "owner" };
        var b = new Facility { Id = 2, Name = "Sân B", OwnerId = "owner" };
        var c = new Facility { Id = 3, Name = "Sân C", OwnerId = "owner" };
        a.Staff.Add(new FacilityStaff { FacilityId = 1, UserId = "manager-1" });
        b.Staff.Add(new FacilityStaff { FacilityId = 2, UserId = "manager-1" });
        b.Staff.Add(new FacilityStaff { FacilityId = 2, UserId = "manager-2" });
        return new List<Facility> { a, b, c }.AsQueryable();
    }

    [Fact]
    public void OperableBy_ChuSan_ThayTatCaCumSan()
    {
        var ids = Facilities().OperableBy("owner", UserRole.Owner).Select(f => f.Id).ToList();
        Assert.Equal(new[] { 1, 2, 3 }, ids);
    }

    [Fact]
    public void OperableBy_ChuSanKhac_CungThayTatCa()
    {
        // Chủ sân là cấp cao nhất: không cần là OwnerId của cụm sân
        var ids = Facilities().OperableBy("owner-2", UserRole.Owner).Select(f => f.Id).ToList();
        Assert.Equal(3, ids.Count);
    }

    [Fact]
    public void OperableBy_QuanLySan_ChiThayCumSanDuocGiao()
    {
        Assert.Equal(new[] { 1, 2 }, Facilities().OperableBy("manager-1", UserRole.FacilityManager).Select(f => f.Id).ToList());
        Assert.Equal(new[] { 2 }, Facilities().OperableBy("manager-2", UserRole.FacilityManager).Select(f => f.Id).ToList());
    }

    [Fact]
    public void OperableBy_QuanLySanChuaDuocGiao_KhongThayGi()
    {
        Assert.Empty(Facilities().OperableBy("manager-3", UserRole.FacilityManager));
    }

    [Theory]
    [InlineData(UserRole.Customer)]
    [InlineData(null)]
    public void OperableBy_KhachHangHoacKhongRoVaiTro_KhongThayGi(UserRole? role)
    {
        // Kể cả khi (vì lý do nào đó) có bản ghi phân công, khách hàng vẫn không vận hành được cụm sân
        Assert.Empty(Facilities().OperableBy("manager-1", role));
    }

    [Theory]
    [InlineData(UserRole.Customer, "Khách hàng")]
    [InlineData(UserRole.FacilityManager, "Quản lý sân")]
    [InlineData(UserRole.Owner, "Chủ sân")]
    public void Label_TenVaiTroTiengViet(UserRole role, string expected)
    {
        Assert.Equal(expected, AppRoles.Label(role));
    }

    [Fact]
    public void AppRoles_StaffGomQuanLyVaChuSan_TenKhopEnum()
    {
        // Claim vai trò là tên enum => chuỗi trong [Authorize(Roles = ...)] phải khớp
        Assert.Equal("FacilityManager", AppRoles.Manager);
        Assert.Equal("Owner", AppRoles.Owner);
        Assert.Equal(new[] { "FacilityManager", "Owner" }, AppRoles.Staff.Split(','));
    }

    [Fact]
    public void UserRole_GiuNguyenGiaTriSo()
    {
        // Migration SplitOwnerManagerRoles dựa vào các giá trị này (cột Role lưu số nguyên)
        Assert.Equal(1, (int)UserRole.Customer);
        Assert.Equal(2, (int)UserRole.FacilityManager);
        Assert.Equal(3, (int)UserRole.Owner);
    }
}
