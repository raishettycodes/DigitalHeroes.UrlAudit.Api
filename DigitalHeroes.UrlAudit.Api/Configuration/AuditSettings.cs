namespace DigitalHeroes.UrlAudit.Api.Configuration
{
    public class AuditSettings
    {
        public int TimeoutSeconds { get; set; } = 10;

        public int CacheDurationMinutes { get; set; } = 5;

        public long MaxResponseSizeBytes { get; set; } = 5 * 1024 * 1024;

        public int MaxRedirects { get; set; } = 5;
    }
}
