using Microsoft.AspNetCore.Mvc;
using AiOpenCloseApi.Models;
using AiOpenCloseApi.Services;
using Microsoft.AspNetCore.Authorization;

namespace AiOpenCloseApi.Controllers
{
    [ApiController]
    [Route("api/ai-open-close")]
    [Authorize(Policy = "AiOpenClose.Write")]
    public sealed class AiOpenCloseController : ControllerBase
    {
        private readonly AiOpenCloseService _service;
        //private readonly IConfiguration _configuration;

        public AiOpenCloseController(
            AiOpenCloseService service,
            IConfiguration configuration)
        {
            _service = service;
            //_configuration = configuration;
        }

        [HttpPost("apply")]
        public async Task<IActionResult> Apply(
    [FromBody] UpdateInventoryStatusRequest request,
    CancellationToken cancellationToken)
        {
            var clientId = User.FindFirst("client_id")?.Value;
            var companyXid = User.FindFirst("company_xid")?.Value;

            var result = await _service.ApplyAsync(request, cancellationToken);

            return Ok(result);
        }

        //private bool IsValidApiKey(string? apiKey)
        //{
        //    var configuredApiKey = _configuration["AiOpenClose:ApiKey"];

        //    if (string.IsNullOrWhiteSpace(configuredApiKey))
        //    {
        //        return false;
        //    }

        //    if (string.IsNullOrWhiteSpace(apiKey))
        //    {
        //        return false;
        //    }

        //    return string.Equals(
        //        configuredApiKey.Trim(),
        //        apiKey.Trim(),
        //        StringComparison.Ordinal);
        //}
    }
}
