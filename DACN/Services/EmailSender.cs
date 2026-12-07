using System;
using System.Net;
using System.Net.Mail;
using System.Threading.Tasks;
using DACN.Data;
using DACN.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DACN.Services
{
    public interface IAppEmailSender
    {
        /// <summary>True khi cấu hình SMTP đã đủ để gửi (mục "Smtp" trong smtp.local.json hoặc appsettings.json).</summary>
        bool IsConfigured { get; }

        /// <summary>Lỗi của lần gửi gần nhất (tiếng Việt, kèm chi tiết gốc); null nếu gửi thành công.</summary>
        string? LastError { get; }

        /// <summary>Lưu email vào bảng EmailMessages và gửi qua SMTP nếu đã cấu hình. Trả về true nếu gửi thành công.</summary>
        Task<bool> SendAsync(string to, string subject, string htmlBody);
    }

    /// <summary>
    /// Gửi email thật qua SMTP (vd Gmail: smtp.gmail.com, cổng 587, dùng "Mật khẩu ứng dụng").
    /// Cấu hình trong code: mục "Smtp" của smtp.local.json (không đẩy lên Git) hoặc appsettings.json / biến môi trường Smtp__*.
    /// Mọi email đều được ghi vào bảng EmailMessages; chưa cấu hình thì chỉ ghi lại, không gửi.
    /// </summary>
    public class SmtpEmailSender : IAppEmailSender
    {
        private readonly ApplicationDbContext _context;
        private readonly IConfiguration _config;
        private readonly ILogger<SmtpEmailSender> _logger;

        public SmtpEmailSender(ApplicationDbContext context, IConfiguration config, ILogger<SmtpEmailSender> logger)
        {
            _context = context;
            _config = config;
            _logger = logger;
        }

        // Đọc lại mỗi lần để nhận ngay thay đổi trong smtp.local.json (file được nạp với reloadOnChange)
        private SmtpSettings Settings => SmtpSettings.FromConfiguration(_config);

        // Có máy chủ nhưng thiếu mật khẩu / sai cổng... thì chưa tính là gửi được
        public bool IsConfigured => Settings is { IsConfigured: true } s && s.Validate() == null;

        public string? LastError { get; private set; }

        public async Task<bool> SendAsync(string to, string subject, string htmlBody)
        {
            var log = new EmailMessage
            {
                To = to.Length > 256 ? to[..256] : to,
                Subject = subject.Length > 250 ? subject[..250] : subject,
                HtmlBody = htmlBody
            };
            _context.EmailMessages.Add(log);

            var s = Settings;
            if (!s.IsConfigured)
            {
                log.Error = "Chưa cấu hình SMTP — email chỉ được lưu trong hệ thống.";
            }
            else if (s.Validate() is { } invalid)
            {
                log.Error = "Cấu hình email sai: " + invalid;
            }
            else
            {
                try
                {
                    using var message = new MailMessage
                    {
                        From = new MailAddress(s.FromAddress, s.FromName),
                        Subject = subject,
                        Body = htmlBody,
                        IsBodyHtml = true,
                        BodyEncoding = System.Text.Encoding.UTF8,
                        SubjectEncoding = System.Text.Encoding.UTF8
                    };
                    message.To.Add(to);

                    using var client = new SmtpClient(s.Host, s.Port)
                    {
                        EnableSsl = s.EnableSsl,
                        DeliveryMethod = SmtpDeliveryMethod.Network,
                        UseDefaultCredentials = false,
                        Credentials = s.User != null ? new NetworkCredential(s.User, s.Password) : null,
                        Timeout = 15000
                    };
                    await client.SendMailAsync(message);
                    log.Sent = true;
                }
                catch (Exception ex)
                {
                    log.Error = SmtpSettings.FriendlyError(ex);
                    _logger.LogWarning(ex, "Không gửi được email tới {To}", to);
                }
            }

            LastError = log.Sent ? null : log.Error;
            await _context.SaveChangesAsync();
            return log.Sent;
        }
    }
}
