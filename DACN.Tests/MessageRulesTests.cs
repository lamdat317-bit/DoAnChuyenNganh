using DACN.Models.Enums;
using DACN.Services;

namespace DACN.Tests;

/// <summary>Tin nhắn nội bộ: Chủ sân chỉ nhắn cho Quản lý sân, Quản lý sân chỉ nhắn cho Chủ sân, Khách hàng không dùng được.</summary>
public class MessageRulesTests
{
    [Fact]
    public void Owner_ChatsWith_Managers()
        => Assert.Equal(UserRole.FacilityManager, MessageService.PartnerOf(UserRole.Owner));

    [Fact]
    public void Manager_ChatsWith_Owners()
        => Assert.Equal(UserRole.Owner, MessageService.PartnerOf(UserRole.FacilityManager));

    [Theory]
    [InlineData(UserRole.Customer)]
    [InlineData(null)]
    public void Customer_Or_Unknown_CannotChat(UserRole? role)
        => Assert.Null(MessageService.PartnerOf(role));
}
