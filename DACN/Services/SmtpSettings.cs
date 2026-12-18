using System;
using System.IO;
using System.Net.Mail;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DACN.Services
{
    /// <summary>Thông số máy chủ gửi mail (mục "Smtp" trong cấu hình).</summary>
    public class SmtpSettings
    {
        public string? Host { get; set; }
        public int Port { get; set; } = 587;
        public bool EnableSsl { get; set; } = true;
        public string? User { get; set; }
        public string? Password { get; set; }
        public string? From { get; set; }
        public string FromName { get; set; } = "DatSan247";

        public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);

        public bool IsGmail => Host != null && Host.Contains("gmail", StringComparison.OrdinalIgnoreCase);

        /// <summary>Địa chỉ người gửi: From, nếu trống thì dùng User (Gmail bắt buộc gửi bằng chính tài khoản đăng nhập).</summary>
        public string FromAddress => From ?? User ?? "no-reply@datsan247.vn";

        /// <summary>Đọc mục "Smtp" từ cấu hình; ô để trống ("") được coi như chưa điền.</summary>
        public static SmtpSettings FromConfiguration(IConfiguration config)
        {
            var s = config.GetSection("Smtp");
            return new SmtpSettings
            {
                Host = Clean(s["Host"]),
                Port = int.TryParse(s["Port"], out var port) && port > 0 ? port : 587,
                EnableSsl = !string.Equals(Clean(s["EnableSsl"]), "false", StringComparison.OrdinalIgnoreCase),
                User = Clean(s["User"]),
                Password = string.IsNullOrEmpty(s["Password"]) ? null : s["Password"],
                From = Clean(s["From"]),
                FromName = Clean(s["FromName"]) ?? "DatSan247"
            }.Normalized();
        }

        /// <summary>
        /// Chuẩn hóa dữ liệu nhập: bỏ khoảng trắng thừa; mật khẩu ứng dụng Gmail hiển thị dạng "abcd efgh ijkl mnop"
        /// nên bỏ hết dấu cách trong mật khẩu khi máy chủ là Gmail.
        /// </summary>
        public SmtpSettings Normalized()
        {
            var copy = (SmtpSettings)MemberwiseClone();
            copy.Host = Clean(Host);
            copy.User = Clean(User);
            copy.From = Clean(From);
            copy.FromName = Clean(FromName) ?? "DatSan247";
            if (string.IsNullOrEmpty(Password))
            {
                copy.Password = null;
            }
            else if (copy.IsGmail)
            {
                copy.Password = Password.Replace(" ", "").Trim();
            }
            return copy;
        }

        /// <summary>Lỗi cấu hình phát hiện được trước khi gửi; null nếu hợp lệ.</summary>
        public string? Validate()
        {
            if (!IsConfigured) return null; // để trống Host = tắt gửi mail thật
            if (Port is < 1 or > 65535) return "Cổng (Port) không hợp lệ.";
            if (Port == 465)
                return "Cổng 465 (SSL ngầm định) không được hỗ trợ — hãy dùng cổng 587 và bật SSL/TLS.";
            if (User != null && Password == null)
                return IsGmail
                    ? "Chưa có Mật khẩu ứng dụng — dán mã 16 chữ cái của Gmail vào ô Mật khẩu ứng dụng."
                    : "Đã nhập tài khoản nhưng chưa có mật khẩu.";
            if (IsGmail && User == null)
                return "Gmail cần nhập địa chỉ Gmail ở ô Tài khoản.";
            if (IsGmail && Password != null && Password.Length != 16)
                return "Mật khẩu ứng dụng Gmail gồm 16 chữ cái. Đừng dùng mật khẩu đăng nhập Gmail thường.";
            // Tài khoản có thể là tên đăng nhập (không có @) với máy chủ khác Gmail
            if (User != null && User.Contains('@') && !MailAddress.TryCreate(User, out _))
                return $"Tài khoản \"{User}\" không phải địa chỉ email hợp lệ.";
            if (From != null && !MailAddress.TryCreate(From, out _))
                return $"Địa chỉ người gửi \"{From}\" không hợp lệ.";
            return null;
        }

        /// <summary>Đổi lỗi SMTP khó hiểu thành hướng dẫn tiếng Việt (kèm thông báo gốc để tra cứu).</summary>
        public static string FriendlyError(Exception ex)
        {
            var raw = ex.InnerException == null ? ex.Message : $"{ex.Message} ({ex.InnerException.Message})";
            string hint;
            if (raw.Contains("5.7.") || raw.Contains("not authenticated", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("Username and Password not accepted", StringComparison.OrdinalIgnoreCase))
            {
                hint = "Máy chủ mail từ chối đăng nhập. Với Gmail: bật Xác minh 2 bước rồi tạo Mật khẩu ứng dụng (16 chữ cái) tại myaccount.google.com/apppasswords và dán vào ô Mật khẩu — không dùng mật khẩu Gmail thường.";
            }
            else if (ex is SmtpException { StatusCode: SmtpStatusCode.MailboxUnavailable } || raw.Contains("5.1."))
            {
                hint = "Địa chỉ người nhận không tồn tại hoặc bị từ chối.";
            }
            else if (raw.Contains("timed out", StringComparison.OrdinalIgnoreCase) || ex is TimeoutException)
            {
                hint = "Hết thời gian chờ máy chủ mail. Kiểm tra Host/Port (Gmail: smtp.gmail.com, cổng 587) và mạng/tường lửa có chặn cổng 587 không.";
            }
            else if (ex.InnerException is System.Security.Authentication.AuthenticationException)
            {
                hint = "Lỗi bắt tay SSL/TLS với máy chủ mail. Kiểm tra cổng (587 + bật SSL/TLS) có khớp với máy chủ không.";
            }
            else if (ex.InnerException is SocketException || ex is SocketException
                     || raw.Contains("No such host", StringComparison.OrdinalIgnoreCase))
            {
                hint = "Không kết nối được tới máy chủ mail. Kiểm tra lại Host và kết nối Internet.";
            }
            else
            {
                hint = "Gửi email thất bại.";
            }
            var text = $"{hint} [Chi tiết: {raw}]";
            return text.Length > 500 ? text[..500] : text;
        }

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>
    /// Lưu cấu hình SMTP do Chủ sân nhập trên web vào file <c>smtp.local.json</c> cạnh appsettings.json.
    /// File này nằm trong .gitignore nên mật khẩu không bị đẩy lên GitHub; Program.cs nạp nó sau cùng nên ghi đè appsettings.json.
    /// </summary>
    public class SmtpSettingsStore
    {
        public const string FileName = "smtp.local.json";

        private readonly IConfiguration _config;
        private readonly IHostEnvironment _env;

        public SmtpSettingsStore(IConfiguration config, IHostEnvironment env)
        {
            _config = config;
            _env = env;
        }

        public string FilePath => Path.Combine(_env.ContentRootPath, FileName);

        public SmtpSettings Current() => SmtpSettings.FromConfiguration(_config);

        public async Task SaveAsync(SmtpSettings settings)
        {
            var s = settings.Normalized();
            var json = JsonSerializer.Serialize(new
            {
                Smtp = new
                {
                    Host = s.Host ?? "",
                    s.Port,
                    s.EnableSsl,
                    User = s.User ?? "",
                    Password = s.Password ?? "",
                    From = s.From ?? "",
                    s.FromName
                }
            }, new JsonSerializerOptions { WriteIndented = true });

            await File.WriteAllTextAsync(FilePath, json);

            // Nạp lại ngay để lần gửi kế tiếp (vd "Gửi thử") dùng cấu hình mới, không phải chờ file watcher
            (_config as IConfigurationRoot)?.Reload();
        }
    }
}
