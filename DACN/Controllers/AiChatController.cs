using System.Security.Claims;
using DACN.Services.Assistant;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DACN.Controllers
{
    /// <summary>
    /// API trợ lý đặt sân (khung chat góc màn hình). Có Gemini API key thì <see cref="GeminiAssistant"/> trả lời tự nhiên
    /// bằng dữ liệu thật lấy từ <see cref="SportAssistant"/>; chưa có key hoặc Gemini lỗi thì <see cref="SportAssistant"/> trả lời trực tiếp.
    /// </summary>
    [ApiController]
    [Route("api/ai")]
    public class AiChatController : ControllerBase
    {
        /// <summary>Tên chính sách giới hạn tần suất (cấu hình ở Program.cs).</summary>
        public const string RateLimitPolicy = "ai-chat";
        public const int MaxQuestionsPerMinute = 20;

        private readonly GeminiAssistant _assistant;

        public AiChatController(GeminiAssistant assistant)
        {
            _assistant = assistant;
        }

        [HttpPost("ask")]
        [EnableRateLimiting(RateLimitPolicy)]
        public async Task<IActionResult> Ask([FromBody] ChatRequest? request)
        {
            // Khách chưa đăng nhập vẫn hỏi được; đã đăng nhập thì trả lời cả về đơn / ví của chính họ
            var userId = User.Identity?.IsAuthenticated == true ? User.FindFirstValue(ClaimTypes.NameIdentifier) : null;
            var response = await _assistant.AskAsync(request?.Message, request?.Context, userId, HttpContext.RequestAborted);
            return Ok(response);
        }
    }
}
