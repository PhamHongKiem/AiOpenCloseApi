using System.Security.Cryptography;
using System.Text;
using AiOpenCloseApi.Options;
using Microsoft.Extensions.Options;

namespace AiOpenCloseApi.Middleware
{
    public sealed class ApiKeyMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ApiKeyOptions _options;
        private readonly ILogger<ApiKeyMiddleware> _logger;

        public ApiKeyMiddleware(
            RequestDelegate next,
            IOptions<ApiKeyOptions> options,
            ILogger<ApiKeyMiddleware> logger)
        {
            _next = next;
            _options = options.Value;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            if (ShouldSkipApiKeyValidation(context))
            {
                await _next(context);
                return;
            }

            if (string.IsNullOrWhiteSpace(_options.Key))
            {
                _logger.LogError("API key is not configured. Missing ApiKey:Key.");
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(new
                {
                    success = false,
                    error = new
                    {
                        code = "API_KEY_NOT_CONFIGURED",
                        message = "API key is not configured."
                    },
                    traceId = context.TraceIdentifier
                });
                return;
            }

            var headerName = string.IsNullOrWhiteSpace(_options.HeaderName)
                ? "X-Api-Key"
                : _options.HeaderName.Trim();

            if (!context.Request.Headers.TryGetValue(headerName, out var extractedApiKey)
                || string.IsNullOrWhiteSpace(extractedApiKey))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new
                {
                    success = false,
                    error = new
                    {
                        code = "API_KEY_MISSING",
                        message = "API key is missing."
                    },
                    traceId = context.TraceIdentifier
                });
                return;
            }

            if (!FixedTimeEquals(_options.Key, extractedApiKey.ToString()))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new
                {
                    success = false,
                    error = new
                    {
                        code = "API_KEY_INVALID",
                        message = "Invalid API key."
                    },
                    traceId = context.TraceIdentifier
                });
                return;
            }

            await _next(context);
        }

        private static bool ShouldSkipApiKeyValidation(HttpContext context)
        {
            var path = context.Request.Path;

            return path.StartsWithSegments("/swagger")
                || path.StartsWithSegments("/health");
        }

        private static bool FixedTimeEquals(string expected, string actual)
        {
            var expectedBytes = Encoding.UTF8.GetBytes(expected.Trim());
            var actualBytes = Encoding.UTF8.GetBytes(actual.Trim());

            return expectedBytes.Length == actualBytes.Length
                && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
        }
    }
}
