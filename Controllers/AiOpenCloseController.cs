using Microsoft.AspNetCore.Mvc;
using AiOpenCloseApi.Models;
using AiOpenCloseApi.Services;

namespace AiOpenCloseApi.Controllers
{
    [ApiController]
    [Route("api/ai-open-close")]
    public sealed class AiOpenCloseController : ControllerBase
    {
        private readonly AiOpenCloseService _service;
        private readonly IConfiguration _configuration;

        public AiOpenCloseController(
            AiOpenCloseService service,
            IConfiguration configuration)
        {
            _service = service;
            _configuration = configuration;
        }

        [HttpPost("apply")]
        public async Task<IActionResult> Apply(
            [FromHeader(Name = "X-Api-Key")] string? apiKey,
            [FromBody] UpdateInventoryStatusRequest request,
            CancellationToken cancellationToken)
        {
            if (!IsValidApiKey(apiKey))
            {
                return Unauthorized(new
                {
                    message = "Invalid API key."
                });
            }

            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var response = await _service.ApplyAsync(request, cancellationToken);

            return Ok(response);
        }

        private bool IsValidApiKey(string? apiKey)
        {
            var configuredApiKey = _configuration["AiOpenClose:ApiKey"];

            if (string.IsNullOrWhiteSpace(configuredApiKey))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return false;
            }

            return string.Equals(
                configuredApiKey.Trim(),
                apiKey.Trim(),
                StringComparison.Ordinal);
        }
    }
}
