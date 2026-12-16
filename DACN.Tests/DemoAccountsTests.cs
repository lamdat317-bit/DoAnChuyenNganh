using DACN.Data;
using Xunit;

namespace DACN.Tests;

public class DemoAccountsTests
{
    [Theory]
    [InlineData("admin@gmail.com")]
    [InlineData("quanly@gmail.com")]
    [InlineData("khach@gmail.com")]
    [InlineData("KHACH@Gmail.com")]
    [InlineData("  admin@gmail.com ")]
    [InlineData("owner@datsan247.vn")]
    [InlineData("customer@example.com")]
    [InlineData("customer@gmail.com")]
    [InlineData("minhanh@example.com")]
    public void IsDemoMailbox_DemoAddresses_True(string email)
    {
        Assert.True(DbInitializer.IsDemoMailbox(email));
    }

    [Theory]
    [InlineData("tenban@gmail.com")]
    [InlineData("admin@gmail.com.vn")]
    [InlineData("")]
    [InlineData(null)]
    public void IsDemoMailbox_OtherAddresses_False(string? email)
    {
        Assert.False(DbInitializer.IsDemoMailbox(email));
    }

    [Fact]
    public void MainDemoAccounts_AreRenamedToNewEmails()
    {
        var map = DbInitializer.RenamedMainDemoAccounts.ToDictionary(r => r.Old, r => r.New);
        Assert.Equal(DbInitializer.DemoOwnerEmail, map["owner@datsan247.vn"]);
        Assert.Equal(DbInitializer.DemoManagerEmail, map["quanly@datsan247.vn"]);
        Assert.Equal(DbInitializer.DemoCustomerEmail, map["customer@example.com"]);
    }

    [Fact]
    public void OldestCustomerEmail_ChainsToNewEmail()
    {
        // customer@gmail.com → customer@example.com (bước cũ) → khach@gmail.com (bước mới), chạy theo đúng thứ tự
        var steps = DbInitializer.RenamedDemoCustomers.Concat(DbInitializer.RenamedMainDemoAccounts).ToList();
        var email = "customer@gmail.com";
        foreach (var (oldEmail, newEmail) in steps)
        {
            if (oldEmail == email) email = newEmail;
        }
        Assert.Equal(DbInitializer.DemoCustomerEmail, email);
    }

    [Fact]
    public void NewEmails_AreDistinctAndNotReusedAsOldEmails()
    {
        var newEmails = new[] { DbInitializer.DemoOwnerEmail, DbInitializer.DemoManagerEmail, DbInitializer.DemoCustomerEmail };
        Assert.Equal(3, newEmails.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var oldEmails = DbInitializer.RenamedMainDemoAccounts.Select(r => r.Old)
            .Concat(DbInitializer.RenamedDemoCustomers.Select(r => r.Old));
        Assert.Empty(newEmails.Intersect(oldEmails, StringComparer.OrdinalIgnoreCase));
    }
}
