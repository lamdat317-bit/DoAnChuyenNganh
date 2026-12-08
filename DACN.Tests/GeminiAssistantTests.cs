using System.Net;
using System.Text.Json.Nodes;
using DACN.Services.Assistant;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DACN.Tests;

/// <summary>
/// Trợ lý chat dùng Gemini: gọi công cụ tra cứu dữ liệu thật, gửi lại thoughtSignature, giữ dữ liệu riêng ở máy chủ,
/// và tự chuyển về trợ lý offline khi chưa có key / Gemini lỗi. Không gọi Google thật: dùng HttpMessageHandler giả.
/// </summary>
public class GeminiAssistantTests
{
    private const string Key = "test-key-123";

    // ============================ Bản giả ============================

    private sealed class FakeOffline : ISportAssistant
    {
        public List<(string? Message, ChatContext? Ctx, string? UserId)> Calls { get; } = new();

        public Task<ChatResponse> AskAsync(string? message, ChatContext? ctx, string? userId)
        {
            Calls.Add((message, ctx, userId));
            return Task.FromResult(new ChatResponse
            {
                Reply = $"[offline] {message}",
                ActionUrl = "/Facility/Details/7",
                ActionText = "Đặt sân ngay",
                QuickSuggestions = new List<string> { "Gợi ý từ dữ liệu" },
                Context = new ChatContext { FacilityId = 7, LastIntent = "Availability", Date = "2026-12-09" }
            });
        }
    }

    private sealed record SentRequest(Uri Url, string? ApiKey, JsonObject Body);

    private sealed class FakeGemini : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _replies = new();
        public List<SentRequest> Requests { get; } = new();

        public FakeGemini Reply(string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            _replies.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body) });
            return this;
        }

        public FakeGemini Throw(Exception ex)
        {
            _replies.Enqueue(() => throw ex);
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Requests.Add(new SentRequest(request.RequestUri!,
                request.Headers.TryGetValues("x-goog-api-key", out var keys) ? keys.Single() : null,
                JsonNode.Parse(body)!.AsObject()));
            if (_replies.Count == 0) throw new Xunit.Sdk.XunitException("Gemini giả không còn câu trả lời nào");
            return _replies.Dequeue()();
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Monitor(GeminiOptions value) : IOptionsMonitor<GeminiOptions>
    {
        public GeminiOptions CurrentValue => value;
        public GeminiOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<GeminiOptions, string?> listener) => null;
    }

    private static (GeminiAssistant Assistant, FakeOffline Offline, FakeGemini Gemini) Create(string? apiKey = Key, IMemoryCache? cache = null)
    {
        var offline = new FakeOffline();
        var gemini = new FakeGemini();
        var assistant = new GeminiAssistant(offline, new Factory(gemini),
            new Monitor(new GeminiOptions { ApiKey = apiKey, Model = "gemini-3.5-flash-lite" }),
            cache ?? new MemoryCache(new MemoryCacheOptions()), TimeProvider.System, NullLogger<GeminiAssistant>.Instance);
        return (assistant, offline, gemini);
    }

    private static string FunctionCall(string question, string id = "call-1") => new JsonObject
    {
        ["candidates"] = new JsonArray(new JsonObject
        {
            ["content"] = new JsonObject
            {
                ["role"] = "model",
                ["parts"] = new JsonArray(new JsonObject
                {
                    ["functionCall"] = new JsonObject
                    {
                        ["name"] = GeminiAssistant.ToolName,
                        ["args"] = new JsonObject { ["cau_hoi"] = question },
                        ["id"] = id
                    },
                    ["thoughtSignature"] = "SIG-abc"
                })
            },
            ["finishReason"] = "STOP"
        })
    }.ToJsonString();

    private static string Text(string text) => new JsonObject
    {
        ["candidates"] = new JsonArray(new JsonObject
        {
            ["content"] = new JsonObject
            {
                ["role"] = "model",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = text, ["thoughtSignature"] = "SIG-text" })
            },
            ["finishReason"] = "STOP"
        })
    }.ToJsonString();

    // ============================ Chọn đường đi ============================

    [Fact]
    public async Task ChuaCoApiKey_TraLoiBangTroLyOffline_KhongGoiGoogle()
    {
        var (assistant, offline, gemini) = Create(apiKey: "  ");

        var r = await assistant.AskAsync("sân cầu lông ở Tân Bình", null, "u1");

        Assert.Equal("offline", r.Engine);
        Assert.Equal("[offline] sân cầu lông ở Tân Bình", r.Reply);
        Assert.Equal("u1", Assert.Single(offline.Calls).UserId);
        Assert.Empty(gemini.Requests);
        Assert.Equal(32, r.Context!.ConversationId!.Length);
    }

    [Theory]
    [InlineData("số dư ví của tôi còn bao nhiêu")]
    [InlineData("đơn của tôi")]
    public async Task CauHoiVeDuLieuRieng_TraLoiOffline_KhongGuiSangGoogle(string message)
    {
        var (assistant, offline, gemini) = Create();

        var r = await assistant.AskAsync(message, null, "u1");

        Assert.Equal("offline", r.Engine);
        Assert.Equal((message, "u1"), (offline.Calls.Single().Message, offline.Calls.Single().UserId));
        Assert.Empty(gemini.Requests);
    }

    // ============================ Gọi công cụ ============================

    [Fact]
    public async Task GoiCongCu_TraLoiBangDuLieuThat_GuiLaiNguyenThoughtSignature()
    {
        var (assistant, offline, gemini) = Create();
        gemini.Reply(FunctionCall("sân pickleball quận 7 tối mai còn trống không"))
              .Reply(Text("Tối mai **Sân A** còn trống lúc **19:00** nhé!"));

        var r = await assistant.AskAsync("tối mai đánh pickleball ở q7 được ko", null, "u1");

        // Câu trả lời của Gemini, còn nút bấm / gợi ý / ngữ cảnh lấy từ dữ liệu tra cứu
        Assert.Equal("gemini", r.Engine);
        Assert.Equal("Tối mai **Sân A** còn trống lúc **19:00** nhé!", r.Reply);
        Assert.Equal("/Facility/Details/7", r.ActionUrl);
        Assert.Equal("Đặt sân ngay", r.ActionText);
        Assert.Equal(new[] { "Gợi ý từ dữ liệu" }, r.QuickSuggestions);
        Assert.Equal(7, r.Context!.FacilityId);
        Assert.Equal(32, r.Context.ConversationId!.Length);

        // Công cụ chỉ tra dữ liệu công khai: không truyền userId dù người hỏi đã đăng nhập
        var call = Assert.Single(offline.Calls);
        Assert.Equal("sân pickleball quận 7 tối mai còn trống không", call.Message);
        Assert.Null(call.UserId);

        Assert.Equal(2, gemini.Requests.Count);
        var first = gemini.Requests[0];
        Assert.Equal(Key, first.ApiKey);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent", first.Url.ToString());
        Assert.DoesNotContain(Key, first.Url.ToString());
        Assert.Equal(GeminiAssistant.ToolName, first.Body["tools"]![0]!["functionDeclarations"]![0]!["name"]!.GetValue<string>());
        Assert.Contains("DatSan247", first.Body["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>());

        // Lần gọi thứ 2: [câu hỏi, nội dung Gemini trả về NGUYÊN VẸN (có thoughtSignature), kết quả công cụ đúng id]
        var contents = gemini.Requests[1].Body["contents"]!.AsArray();
        Assert.Equal(3, contents.Count);
        Assert.Equal("model", contents[1]!["role"]!.GetValue<string>());
        Assert.Equal("SIG-abc", contents[1]!["parts"]![0]!["thoughtSignature"]!.GetValue<string>());
        var functionResponse = contents[2]!["parts"]![0]!["functionResponse"]!;
        Assert.Equal("user", contents[2]!["role"]!.GetValue<string>());
        Assert.Equal("call-1", functionResponse["id"]!.GetValue<string>());
        Assert.Equal(GeminiAssistant.ToolName, functionResponse["name"]!.GetValue<string>());
        Assert.Equal("[offline] sân pickleball quận 7 tối mai còn trống không", functionResponse["response"]!["ket_qua"]!.GetValue<string>());
    }

    [Fact]
    public async Task GeminiHoiDonCuaNguoiDung_TraLoiThangBangOffline_KhongGuiDuLieuRieng()
    {
        var (assistant, offline, gemini) = Create();
        gemini.Reply(FunctionCall("đơn của tôi"));

        var r = await assistant.AskAsync("kiểm tra giúp mình với", null, "u1");

        Assert.Equal("offline", r.Engine);
        Assert.Equal("[offline] đơn của tôi", r.Reply);
        Assert.Equal("u1", Assert.Single(offline.Calls).UserId);
        Assert.Single(gemini.Requests); // không có lần gọi thứ 2 mang dữ liệu đơn sang Google
    }

    [Fact]
    public async Task GeminiGoiCongCuMaiKhongDung_DungKetQuaTraCuuCuoi()
    {
        var (assistant, offline, gemini) = Create();
        for (int i = 1; i <= 4; i++) gemini.Reply(FunctionCall($"sân bóng đá số {i}", $"call-{i}"));

        var r = await assistant.AskAsync("sân bóng đá nào tốt", null, null);

        Assert.Equal(4, gemini.Requests.Count);
        Assert.Equal(3, offline.Calls.Count);
        Assert.Equal("offline", r.Engine);
        Assert.Equal("[offline] sân bóng đá số 3", r.Reply);
    }

    // ============================ Lỗi → trợ lý offline ============================

    [Fact]
    public async Task Loi429HetLuotMienPhi_TraLoiOffline_VaTamNghiGoiGemini()
    {
        var (assistant, offline, gemini) = Create();
        gemini.Reply("""{"error":{"code":429,"message":"Resource exhausted","status":"RESOURCE_EXHAUSTED"}}""", HttpStatusCode.TooManyRequests);

        var r1 = await assistant.AskAsync("sân cầu lông ở Tân Bình", null, "u1");
        var r2 = await assistant.AskAsync("sân tennis ở quận 2", null, "u1");

        Assert.Equal(("offline", "offline"), (r1.Engine, r2.Engine));
        Assert.Single(gemini.Requests); // câu thứ 2 không gọi lại Google trong thời gian tạm nghỉ
        Assert.Equal(new[] { "sân cầu lông ở Tân Bình", "sân tennis ở quận 2" }, offline.Calls.Select(c => c.Message));
        Assert.All(offline.Calls, c => Assert.Equal("u1", c.UserId));
    }

    [Theory]
    [InlineData("đây không phải JSON")]
    [InlineData("{}")]
    [InlineData("""{"promptFeedback":{"blockReason":"SAFETY"}}""")]
    [InlineData("""{"candidates":[{"finishReason":"SAFETY"}]}""")]
    [InlineData("""{"candidates":[{"content":{"role":"model","parts":[{"text":"   "}]},"finishReason":"STOP"}]}""")]
    public async Task PhanHoiKhongDungDuoc_TraLoiOffline(string body)
    {
        var (assistant, offline, gemini) = Create();
        gemini.Reply(body);

        var r = await assistant.AskAsync("sân cầu lông ở Tân Bình", null, "u1");

        Assert.Equal("offline", r.Engine);
        Assert.Equal("[offline] sân cầu lông ở Tân Bình", r.Reply);
        Assert.Single(gemini.Requests);
    }

    [Fact]
    public async Task MatKetNoiHoacQuaGio_TraLoiOffline()
    {
        var (assistant, _, gemini) = Create();
        gemini.Throw(new HttpRequestException("Không kết nối được")).Throw(new TaskCanceledException("Quá thời gian"));

        var r1 = await assistant.AskAsync("sân cầu lông ở Tân Bình", null, null);
        var r2 = await assistant.AskAsync("sân tennis ở quận 2", null, null);

        Assert.Equal(("offline", "offline"), (r1.Engine, r2.Engine));
    }

    // ============================ Lịch sử hội thoại ============================

    [Fact]
    public async Task NhoCauTruocTheoCuocTroChuyen_KhongLanSangNguoiKhac()
    {
        var (assistant, _, gemini) = Create();
        gemini.Reply(Text("Có 2 sân cầu lông ở Tân Bình.")).Reply(Text("Sân B rẻ hơn.")).Reply(Text("Chào bạn."));

        var r1 = await assistant.AskAsync("sân cầu lông ở Tân Bình", null, "u1");
        var ctx = new ChatContext { ConversationId = r1.Context!.ConversationId };
        await assistant.AskAsync("còn sân nào rẻ hơn không", ctx, "u1");
        await assistant.AskAsync("còn sân nào rẻ hơn không", ctx, "u2"); // người khác dùng lại mã cuộc trò chuyện

        Assert.Single(gemini.Requests[0].Body["contents"]!.AsArray());
        var second = gemini.Requests[1].Body["contents"]!.AsArray();
        Assert.Equal(3, second.Count);
        Assert.Equal("sân cầu lông ở Tân Bình", second[0]!["parts"]![0]!["text"]!.GetValue<string>());
        Assert.Equal("SIG-text", second[1]!["parts"]![0]!["thoughtSignature"]!.GetValue<string>());
        Assert.Single(gemini.Requests[2].Body["contents"]!.AsArray());
    }

    // ============================ Định dạng ============================

    [Fact]
    public void CleanReply_DoiMarkdownVeDangKhungChatHienThiDuoc()
    {
        var text = "## Sân gần bạn\r\n* **Sân A**: 200.000đ\n- Sân B\n\n\n\nXem [trang sân](https://datsan247.vn/san/1)  ";

        Assert.Equal("**Sân gần bạn**\n• **Sân A**: 200.000đ\n• Sân B\n\nXem trang sân (https://datsan247.vn/san/1)",
            GeminiAssistant.CleanReply(text));
    }
}
