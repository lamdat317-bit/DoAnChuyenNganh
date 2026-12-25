using Microsoft.Extensions.Options;

namespace DACN.Services.Payout
{
    /// <summary>
    /// Job nền: gửi các yêu cầu rút sang cổng chi rồi hỏi lại kết quả. Cổng báo tiền đã tới thì tự xác nhận,
    /// báo thất bại thì tự trả tiền về ví, chưa rõ kết quả thì để lượt sau hỏi tiếp.
    /// </summary>
    public class PayoutWorker : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly PayoutOptions _options;
        private readonly ILogger<PayoutWorker> _logger;

        public PayoutWorker(IServiceScopeFactory scopeFactory, IOptions<PayoutOptions> options, ILogger<PayoutWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled) return;

            using var timer = new PeriodicTimer(Interval);
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    try
                    {
                        await RunOnceAsync(stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        _logger.LogWarning(ex, "Không xử lý được các yêu cầu rút tiền đang chuyển (sẽ thử lại sau {Seconds}s).", Interval.TotalSeconds);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Ứng dụng đang tắt
            }
        }

        private async Task RunOnceAsync(CancellationToken stoppingToken)
        {
            List<long> ids;
            using (var scope = _scopeFactory.CreateScope())
                ids = await scope.ServiceProvider.GetRequiredService<IWithdrawalService>().GetProcessingIdsAsync(stoppingToken);

            foreach (var id in ids)
            {
                // Mỗi yêu cầu một scope riêng: 1 yêu cầu lỗi không chặn các yêu cầu còn lại
                using var scope = _scopeFactory.CreateScope();
                try
                {
                    await scope.ServiceProvider.GetRequiredService<IWithdrawalService>().ProcessPayoutAsync(id, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Chưa xử lý được yêu cầu rút tiền {Id}, sẽ thử lại", id);
                }
            }
        }
    }
}
