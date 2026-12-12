using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DACN.Services
{
    /// <summary>Một email đang chờ gửi.</summary>
    public sealed record QueuedEmail(string To, string Subject, string HtmlBody);

    /// <summary>
    /// Hàng đợi email thông báo. Yêu cầu web và job nền chỉ đưa email vào hàng đợi rồi làm tiếp việc của mình,
    /// nên máy chủ mail chậm hoặc treo không làm đứng thao tác hủy đơn, thanh toán hay job nhả sân.
    /// Hàng đợi nằm trong bộ nhớ: ứng dụng tắt khi email chưa gửi thì email đó bị bỏ qua (thông báo trên web vẫn còn).
    /// </summary>
    public sealed class EmailQueue
    {
        /// <summary>Số email chờ tối đa; đầy thì bỏ email cũ nhất.</summary>
        public const int Capacity = 1000;

        private readonly Channel<QueuedEmail> _channel;

        public EmailQueue(ILogger<EmailQueue> logger)
        {
            _channel = Channel.CreateBounded<QueuedEmail>(
                new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
                dropped => logger.LogWarning("Hàng đợi email đầy, bỏ email \"{Subject}\" gửi tới {To}", dropped.Subject, dropped.To));
        }

        public void Enqueue(string to, string subject, string htmlBody) =>
            _channel.Writer.TryWrite(new QueuedEmail(to, subject, htmlBody));

        public ChannelReader<QueuedEmail> Reader => _channel.Reader;
    }

    /// <summary>Job nền gửi lần lượt các email trong <see cref="EmailQueue"/>; mỗi email dùng DbContext riêng để ghi nhật ký.</summary>
    public sealed class EmailQueueWorker : BackgroundService
    {
        private readonly EmailQueue _queue;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<EmailQueueWorker> _logger;

        public EmailQueueWorker(EmailQueue queue, IServiceScopeFactory scopeFactory, ILogger<EmailQueueWorker> logger)
        {
            _queue = queue;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await foreach (var mail in _queue.Reader.ReadAllAsync(stoppingToken))
                {
                    try
                    {
                        using var scope = _scopeFactory.CreateScope();
                        await scope.ServiceProvider.GetRequiredService<IAppEmailSender>().SendAsync(mail.To, mail.Subject, mail.HtmlBody);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Không xử lý được email \"{Subject}\"", mail.Subject);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Ứng dụng đang tắt
            }
        }
    }
}
