using Microsoft.Extensions.Options;

namespace DACN.Services.VnPay
{
    /// <summary>
    /// Job chạy nền: hỏi lại VNPay những lần nạp chưa có kết quả và đóng các lần nạp quá hạn. Cần job này vì khách có thể đóng tab ngay sau khi trả tiền,
    /// còn IPN không gọi tới được khi chạy trên localhost: nếu chỉ chờ VNPay báo về thì giao dịch treo mãi và tiền không vào ví.
    /// </summary>
    public class VnPayReconcileWorker : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan RecheckAfter = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan RecheckAfterExpired = TimeSpan.FromMinutes(15);
        private const int MaxPerRun = 20;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly VnPayOptions _options;
        private readonly TimeProvider _time;
        private readonly ILogger<VnPayReconcileWorker> _logger;

        /// <summary>Lần nạp → lúc được hỏi lại lần tới. Chỉ để giãn số lần gọi VNPay nên mất khi khởi động lại cũng không sao.</summary>
        private readonly Dictionary<long, DateTimeOffset> _nextCheck = new();

        public VnPayReconcileWorker(IServiceScopeFactory scopeFactory, IOptions<VnPayOptions> options, TimeProvider time, ILogger<VnPayReconcileWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _time = time;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.IsConfigured) return;

            using var timer = new PeriodicTimer(Interval);
            try
            {
                do
                {
                    try
                    {
                        await RunOnceAsync(stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        _logger.LogWarning(ex, "Không thể kiểm tra các lần nạp VNPay đang chờ (sẽ thử lại sau {Seconds}s).", Interval.TotalSeconds);
                    }
                }
                while (await timer.WaitForNextTickAsync(stoppingToken));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Ứng dụng đang tắt
            }
        }

        private async Task RunOnceAsync(CancellationToken stoppingToken)
        {
            List<long> toCheck;
            using (var scope = _scopeFactory.CreateScope())
                toCheck = await scope.ServiceProvider.GetRequiredService<IVnPayService>().GetIdsToCheckAsync(stoppingToken);

            foreach (var done in _nextCheck.Keys.Except(toCheck).ToList()) _nextCheck.Remove(done);

            var now = _time.GetUtcNow();
            foreach (var id in toCheck.Where(id => !_nextCheck.TryGetValue(id, out var at) || at <= now).Take(MaxPerRun))
            {
                // Mỗi lần nạp một scope riêng: 1 lần lỗi không ảnh hưởng các lần còn lại
                using var scope = _scopeFactory.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<IVnPayService>().ReconcileAsync(id, cancellationToken: stoppingToken);
                // Link còn hạn: hỏi đều để khách thấy kết quả sớm. Đã quá hạn mà VNPay đang lỗi: hỏi thưa lại
                bool open = result.TopUp != null && now < result.TopUp.CreatedAt.AddMinutes(_options.ExpireMinutes + VnPayService.ExpireGraceMinutes);
                _nextCheck[id] = now + (open ? RecheckAfter : RecheckAfterExpired);

                if (result.Status == VnPayCallbackStatus.Succeeded && result.TopUp != null)
                {
                    // Khách không ở trang trả về nên không thấy thông báo thành công: báo ở chuông
                    await scope.ServiceProvider.GetRequiredService<INotificationService>().NotifyUserAsync(result.TopUp.UserId,
                        $"Đã nạp {Money.Vnd(result.TopUp.Amount)} vào ví", result.Message, "/Wallet", "bi-credit-card");
                }
            }
        }
    }
}
