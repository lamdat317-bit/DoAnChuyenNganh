using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace DACN.Services.Payout
{
    /// <summary>Cấu hình tự chuyển khoản khi rút tiền (mục "Payout").</summary>
    public class PayoutOptions
    {
        public const string SectionName = "Payout";

        /// <summary>Bật: mọi yêu cầu rút được tự chuyển khoản ngay. Tắt: Chủ sân tự chuyển khoản rồi xác nhận.</summary>
        public bool Enabled { get; set; }

        /// <summary>Cổng mô phỏng: số giây từ lúc nhận lệnh tới lúc báo kết quả.</summary>
        public int SimulatedDelaySeconds { get; set; } = 10;
    }

    public enum PayoutState
    {
        /// <summary>Chưa biết kết quả (mất mạng, cổng lỗi): phải hỏi lại, KHÔNG được trả tiền về ví vì tiền có thể đã đi.</summary>
        Unknown,
        /// <summary>Cổng khẳng định chưa từng nhận lệnh có mã này.</summary>
        NotFound,
        /// <summary>Cổng đã nhận lệnh, đang chuyển.</summary>
        Processing,
        /// <summary>Tiền đã tới tài khoản nhận.</summary>
        Succeeded,
        /// <summary>Cổng khẳng định không chuyển được, tiền không rời tài khoản nguồn.</summary>
        Failed
    }

    /// <param name="Detail">Mã giao dịch khi thành công, lý do khi thất bại.</param>
    public sealed record PayoutResult(PayoutState State, string? Detail = null);

    /// <param name="Reference">Mã chống trùng: gửi lại cùng mã thì cổng không chuyển tiền lần thứ hai.</param>
    public sealed record PayoutOrder(string Reference, long Amount, string BankBin, string AccountNo, string AccountName);

    /// <summary>
    /// Cổng chi tiền ra tài khoản ngân hàng. Muốn nối cổng thật (payOS, ZaloPay...) thì viết thêm một lớp cài đặt interface này
    /// và đổi dòng đăng ký trong Program.cs; phần giữ tiền, xác nhận và trả tiền về ví không phải sửa.
    /// </summary>
    public interface IPayoutGateway
    {
        /// <summary>Cổng mô phỏng, không có tiền thật được chuyển: giao diện phải ghi rõ cho người dùng biết.</summary>
        bool IsSimulated { get; }

        Task<PayoutResult> SubmitAsync(PayoutOrder order, CancellationToken cancellationToken = default);

        Task<PayoutResult> QueryAsync(string reference, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Cổng chi mô phỏng dùng khi demo: nhận lệnh, vài giây sau báo tiền đã tới. Số tài khoản nhận kết thúc bằng 0000 thì báo thất bại
    /// để xem được luồng trả tiền về ví. Lệnh chỉ nằm trong bộ nhớ: khởi động lại app thì cổng trả lời NotFound và job gửi lại đúng mã cũ.
    /// </summary>
    public class SimulatedPayoutGateway : IPayoutGateway
    {
        public const string FailingAccountSuffix = "0000";

        private readonly ConcurrentDictionary<string, (PayoutOrder Order, DateTimeOffset DoneAt)> _orders = new();
        private readonly PayoutOptions _options;
        private readonly TimeProvider _time;

        public SimulatedPayoutGateway(IOptions<PayoutOptions> options, TimeProvider time)
        {
            _options = options.Value;
            _time = time;
        }

        public bool IsSimulated => true;

        public Task<PayoutResult> SubmitAsync(PayoutOrder order, CancellationToken cancellationToken = default)
        {
            _orders.TryAdd(order.Reference, (order, _time.GetUtcNow().AddSeconds(_options.SimulatedDelaySeconds)));
            return QueryAsync(order.Reference, cancellationToken);
        }

        public Task<PayoutResult> QueryAsync(string reference, CancellationToken cancellationToken = default)
        {
            if (!_orders.TryGetValue(reference, out var o)) return Task.FromResult(new PayoutResult(PayoutState.NotFound));
            if (_time.GetUtcNow() < o.DoneAt) return Task.FromResult(new PayoutResult(PayoutState.Processing));
            return Task.FromResult(o.Order.AccountNo.EndsWith(FailingAccountSuffix)
                ? new PayoutResult(PayoutState.Failed, "Ngân hàng báo tài khoản nhận không tồn tại")
                : new PayoutResult(PayoutState.Succeeded, $"MP{reference[^10..].ToUpperInvariant()}"));
        }
    }
}
