
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AiOpenCloseApi.Dtos;
using global::AiOpenCloseApi.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;

namespace AiOpenCloseApi.Controllers
{
    [ApiController]
    [Route("api/auth")]
    public sealed class AuthController : ControllerBase
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<AuthController> _logger;

        public AuthController(
            IConfiguration configuration,
            ILogger<AuthController> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        [AllowAnonymous]
        [HttpPost("token")]
        public IActionResult CreateToken([FromBody] TokenRequest request)
        {
            if (request is null ||
                string.IsNullOrWhiteSpace(request.ClientId) ||
                string.IsNullOrWhiteSpace(request.ClientSecret))
            {
                return BadRequest(new
                {
                    message = "clientId and clientSecret are required."
                });
            }

            var configuredClientId = _configuration["ApiClient:ClientId"];
            var configuredClientSecret = _configuration["ApiClient:ClientSecret"];

            if (string.IsNullOrWhiteSpace(configuredClientId) ||
                string.IsNullOrWhiteSpace(configuredClientSecret))
            {
                _logger.LogError("API client configuration is missing.");
                return StatusCode(500, new
                {
                    message = "Authentication configuration error."
                });
            }

            if (!FixedTimeEquals(configuredClientId, request.ClientId) ||
                !FixedTimeEquals(configuredClientSecret, request.ClientSecret))
            {
                _logger.LogWarning(
                    "Invalid client credentials. ClientId={ClientId}",
                    request.ClientId);

                return Unauthorized(new
                {
                    message = "Invalid client credentials."
                });
            }

            var signingKey = _configuration["Jwt:SigningKey"];
            var issuer = _configuration["Jwt:Issuer"];
            var audience = _configuration["Jwt:Audience"];
            var accessTokenMinutes = _configuration.GetValue<int>("Jwt:AccessTokenMinutes", 30);

            if (string.IsNullOrWhiteSpace(signingKey) || signingKey.Length < 32)
            {
                _logger.LogError("JWT signing key is missing or too short.");
                return StatusCode(500, new
                {
                    message = "JWT configuration error."
                });
            }

            var companyXid = _configuration["ApiClient:CompanyXid"] ?? "2";
            var scope = _configuration["ApiClient:Scope"] ?? "aiopenclose.write";

            var now = DateTime.UtcNow;
            var expires = now.AddMinutes(accessTokenMinutes);

            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub, configuredClientId),
                new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
                new("client_id", configuredClientId),
                new("company_xid", companyXid),
                new("scope", scope)
            };

            var keyBytes = Encoding.UTF8.GetBytes(signingKey);
            var securityKey = new SymmetricSecurityKey(keyBytes);

            var credentials = new SigningCredentials(
                securityKey,
                SecurityAlgorithms.HmacSha256);

            var token = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: claims,
                notBefore: now,
                expires: expires,
                signingCredentials: credentials);

            var accessToken = new JwtSecurityTokenHandler().WriteToken(token);

            return Ok(new TokenResponse
            {
                TokenType = "Bearer",
                AccessToken = accessToken,
                ExpiresIn = accessTokenMinutes * 60
            });
        }

        private static bool FixedTimeEquals(string expected, string actual)
        {
            var expectedBytes = Encoding.UTF8.GetBytes(expected.Trim());
            var actualBytes = Encoding.UTF8.GetBytes(actual.Trim());

            return expectedBytes.Length == actualBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
        }
    }
}
