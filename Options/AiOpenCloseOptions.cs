namespace AiOpenCloseApi.Options
{
    public sealed class AiOpenCloseOptions
    {
        public int ApiUserXid { get; set; } = 1301;

        public string ApiUserName { get; set; } = "api.ai-open-close";

        public string SourceType { get; set; } = "API";

        public string SourceRef { get; set; } = "AI_OPEN_CLOSE";

        public int DefaultCompanyXid { get; set; } = 2;

        public int DefaultLastEditByXid { get; set; } = 1301;

        public string DefaultBookingAcross { get; set; } = "N";

        public string DefaultValidOn { get; set; } = "YYYYYYY";

        public string DefaultReason { get; set; } = "BOD";
    }
}
