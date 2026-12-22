using Exam.Core.DTOs.QuestionBank;
using Exam.Core.Interfaces;
using Exam.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Exam.Controllers
{
    [ApiController]
    [Route("api/question-bank")]
    [Authorize]
    public class QuestionBankController : ControllerBase
    {
        private readonly IQuestionBankService _bank;
        private readonly IWebHostEnvironment _env;
        private readonly IConfiguration _config;

        public QuestionBankController(IQuestionBankService bank, IWebHostEnvironment env, IConfiguration config)
        {
            _bank = bank;
            _env = env;
            _config = config;
        }

        /// <summary>CSV upsert by Qnum into QuestionBank (not exam Questions).</summary>
        [HttpPost("import")]
        [RequestSizeLimit(52_428_800)]
        public async Task<IActionResult> Import(IFormFile? file, CancellationToken cancellationToken)
        {
            if (!RoleClaims.IsAdmin(User) && !RoleClaims.IsTeacher(User)) return Forbid();

            if (file is { Length: > 0 })
            {
                await using var stream = file.OpenReadStream();
                var uploaded = await _bank.ImportCsvAsync(stream, cancellationToken);
                return Ok(uploaded);
            }

            if (Request.ContentLength is > 0)
            {
                var fromBody = await _bank.ImportCsvAsync(Request.Body, cancellationToken);
                return Ok(fromBody);
            }

            return BadRequest(new { message = "CSV faylı göndərin (multipart field: file) və ya text/csv body." });
        }

        /// <summary>Admin: distinct MainTopic values with pending/approved counts.</summary>
        [HttpGet("topics")]
        public async Task<IActionResult> Topics(CancellationToken cancellationToken)
        {
            if (!RoleClaims.IsAdmin(User)) return Forbid();
            return Ok(await _bank.ListTopicsAsync(cancellationToken));
        }

        /// <summary>Admin: bank rows for one topic as exam cards. Approved items are skipped by default.</summary>
        [HttpGet("cards")]
        public async Task<IActionResult> Cards(
            [FromQuery] string? topic,
            [FromQuery] bool skipApproved = true,
            CancellationToken cancellationToken = default)
        {
            if (!RoleClaims.IsAdmin(User)) return Forbid();
            return Ok(await _bank.ListCardsAsync(topic, skipApproved, cancellationToken));
        }

        /// <summary>Admin: add a new bank card (stem, answers, optional figure after create).</summary>
        [HttpPost("cards")]
        public async Task<IActionResult> Create([FromBody] CreateBankCardDto dto, CancellationToken cancellationToken)
        {
            if (!RoleClaims.IsAdmin(User)) return Forbid();
            try
            {
                return Ok(await _bank.CreateCardAsync(dto, cancellationToken));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        /// <summary>Admin: edit stem, answers, optional figure URL on a bank card.</summary>
        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateBankCardDto dto, CancellationToken cancellationToken)
        {
            if (!RoleClaims.IsAdmin(User)) return Forbid();
            var card = await _bank.UpdateCardAsync(id, dto, cancellationToken);
            return card == null ? NotFound(new { message = "Bank sualı tapılmadı." }) : Ok(card);
        }

        /// <summary>Admin: mark a bank card as approved so the review queue skips it.</summary>
        [HttpPost("{id:int}/approve")]
        public async Task<IActionResult> Approve(int id, CancellationToken cancellationToken)
        {
            if (!RoleClaims.IsAdmin(User)) return Forbid();
            var card = await _bank.ApproveCardAsync(id, cancellationToken);
            return card == null ? NotFound(new { message = "Bank sualı tapılmadı." }) : Ok(card);
        }

        /// <summary>Admin: attach one PNG/SVG/JPEG figure to that bank card (stem + figure, no text-only copy).</summary>
        [HttpPost("{id:int}/figure")]
        [RequestSizeLimit(10_485_760)]
        [RequestFormLimits(MultipartBodyLengthLimit = 10_485_760)]
        public async Task<IActionResult> UploadCardFigure(int id, IFormFile? file, CancellationToken cancellationToken)
        {
            if (!RoleClaims.IsAdmin(User)) return Forbid();
            if (file is null || file.Length == 0)
                return BadRequest(new { message = "Fiqur şəkli göndərin (PNG, SVG, JPEG, WebP, GIF)." });
            if (!IsFigureFile(file.FileName))
                return BadRequest(new { message = "Yalnız PNG, SVG, JPEG, WebP və ya GIF qəbul olunur." });

            var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var destDir = Path.Combine(webRoot, "figures");
            Directory.CreateDirectory(destDir);

            var ext = Path.GetExtension(file.FileName);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
            var safeExt = ext.ToLowerInvariant();
            var name = $"card-{id}-{DateTime.UtcNow:yyyyMMddHHmmss}{safeExt}";
            var dest = Path.Combine(destDir, name);
            await using (var stream = file.OpenReadStream())
            await using (var fs = System.IO.File.Create(dest))
            {
                await stream.CopyToAsync(fs, cancellationToken);
            }

            var baseUrl = (_config["FileStorage:PublicBaseUrl"] ?? "").TrimEnd('/');
            var url = string.IsNullOrWhiteSpace(baseUrl) ? $"/figures/{name}" : $"{baseUrl}/figures/{name}";
            var card = await _bank.SetFigureAsync(id, url, cancellationToken);
            return card == null ? NotFound(new { message = "Bank sualı tapılmadı." }) : Ok(card);
        }

        private static bool IsFigureFile(string name)
        {
            var ext = Path.GetExtension(name);
            return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".svg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".gif", StringComparison.OrdinalIgnoreCase);
        }
    }
}
