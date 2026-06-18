using AiOpenCloseApi.Models;
using AiOpenCloseApi.Services;
using Microsoft.AspNetCore.Mvc;

namespace AiOpenCloseApi.Controllers
{
    [ApiController]
    [Route("api/ai-open-close")]
    public sealed class AiOpenCloseController : ControllerBase
    {
        private readonly IAiOpenCloseService _service;

        public AiOpenCloseController(IAiOpenCloseService service)
        {
            _service = service;
        }

        [HttpPost("apply")]
        public async Task<IActionResult> Apply(
            [FromBody] UpdateInventoryStatusRequest request,
            CancellationToken cancellationToken)
        {
            var response = await _service.ApplyAsync(request, cancellationToken);
            return Ok(response);
        }
    }
}
