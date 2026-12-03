using System.Net.Mail;
using DACN.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace DACN.Tests;

/// <summary>Cấu hình gửi email thật (Gmail SMTP): đọc, kiểm tra, lưu file và thông báo lỗi.</summary>
public class SmtpSettingsTests
{
    private static SmtpSettings Gmail(string? password = "abcdefghijklmnop") => new()
    {
        Host = "smtp.gmail.com",
        Port = 587,
        EnableSsl = true,
        User = "tenban@gmail.com",
        Password = password
    };

    [Fact]
    public void FromConfiguration_OTrong_CoiNhuChuaCauHinh()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:Host"] = "  ",
            ["Smtp:Port"] = "587",
            ["Smtp:User"] = "",
            ["Smtp:From"] = "",
            ["Smtp:FromName"] = ""
        }).Build();

        var s = SmtpSettings.FromConfiguration(config);

        Assert.False(s.IsConfigured);
        Assert.Null(s.User);
        Assert.Equal("DatSan247", s.FromName);
        Assert.Null(s.Validate());
    }

    [Fact]
    public void Normalized_GmailBoDauCachTrongMatKhauUngDung()
    {
        var s = Gmail("abcd efgh ijkl mnop").Normalized();

        Assert.Equal("abcdefghijklmnop", s.Password);
        Assert.Null(s.Validate());
    }

    [Fact]
    public void FromAddress_TrongThiDungTaiKhoan()
    {
        Assert.Equal("tenban@gmail.com", Gmail().FromAddress);
        var withFrom = Gmail();
        withFrom.From = "datsan@gmail.com";
        Assert.Equal("datsan@gmail.com", withFrom.FromAddress);
    }

    [Theory]
    [InlineData(465, "587")]
    [InlineData(0, "Port")]
    public void Validate_CongSai(int port, string expectedFragment)
    {
        var s = Gmail();
        s.Port = port;
        Assert.Contains(expectedFragment, s.Validate());
    }

    [Fact]
    public void Validate_GmailCanMatKhauUngDung16KyTu()
    {
        Assert.NotNull(Gmail(password: null).Validate());           // có tài khoản mà thiếu mật khẩu
        Assert.Contains("16", Gmail(password: "matkhauthuong").Validate()); // dùng nhầm mật khẩu Gmail thường

        var noUser = Gmail();
        noUser.User = null;
        Assert.NotNull(noUser.Validate());
    }

    [Fact]
    public void Validate_DiaChiNguoiGuiSai()
    {
        var s = Gmail();
        s.From = "khong-phai-email";
        Assert.NotNull(s.Validate());
    }

    [Fact]
    public void FriendlyError_GmailTuChoiDangNhap_HuongDanMatKhauUngDung()
    {
        var ex = new SmtpException("The SMTP server requires a secure connection or the client was not authenticated. The server response was: 5.7.0 Authentication Required.");

        var message = SmtpSettings.FriendlyError(ex);

        Assert.Contains("Mật khẩu ứng dụng", message);
        Assert.Contains("5.7.0", message); // vẫn giữ lỗi gốc để tra cứu
        Assert.True(message.Length <= 500);
    }

    [Fact]
    public void FriendlyError_HetThoiGian()
    {
        var message = SmtpSettings.FriendlyError(new SmtpException("The operation has timed out."));
        Assert.Contains("587", message);
    }

    [Fact]
    public async Task Store_LuuFileVaNapLaiNgay()
    {
        var dir = Directory.CreateTempSubdirectory("smtp-test-").FullName;
        try
        {
            var config = new ConfigurationBuilder()
                .SetBasePath(dir)
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Smtp:Host"] = "" }) // như appsettings.json
                .AddJsonFile(SmtpSettingsStore.FileName, optional: true, reloadOnChange: false)
                .Build();
            var store = new SmtpSettingsStore(config, new TestEnv(dir));
            Assert.False(store.Current().IsConfigured);

            await store.SaveAsync(Gmail("abcd efgh ijkl mnop"));

            Assert.True(File.Exists(Path.Combine(dir, SmtpSettingsStore.FileName)));
            var saved = store.Current();
            Assert.True(saved.IsConfigured);
            Assert.Equal("smtp.gmail.com", saved.Host);
            Assert.Equal("tenban@gmail.com", saved.User);
            Assert.Equal("abcdefghijklmnop", saved.Password);
            Assert.True(saved.EnableSsl);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class TestEnv(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "DACN";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
