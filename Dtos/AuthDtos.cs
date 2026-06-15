namespace AiOpenCloseApi.Dtos
{
    public sealed class TokenRequest
    {
        public string? ClientId { get; set; }
        public string? ClientSecret { get; set; }
    }

    public sealed class TokenResponse
    {
        public string TokenType { get; set; } = "Bearer";
        public string AccessToken { get; set; } = "";
        public int ExpiresIn { get; set; }
    }
}
