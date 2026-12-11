using NzbDrone.Core.Configuration;
using NzbDrone.Core.MetadataSource.Hardcover;
using Readarr.Http.REST;

namespace Prowlarr.Api.V1.Config
{
    public class DevelopmentConfigResource : RestResource
    {
        public string MetadataSource { get; set; }

        // The Hardcover API token is never returned: an unset token reads as an empty string and
        // a set token reads as a fixed mask. Posts of the mask (or a missing field) are treated
        // as "unchanged" so saving the form cannot overwrite a stored key.
        public string HardcoverApiToken { get; set; }

        // Informational only: true when READARR_HARDCOVER_API_KEY is set and therefore wins over
        // any value stored from the UI. A boolean leaks nothing about the token itself.
        public bool HardcoverApiKeyFromEnv { get; set; }

        public string ConsoleLogLevel { get; set; }
        public bool LogSql { get; set; }
        public int LogRotate { get; set; }
        public bool FilterSentryEvents { get; set; }
    }

    public static class DevelopmentConfigResourceMapper
    {
        public static DevelopmentConfigResource ToResource(this IConfigFileProvider model, IConfigService configService)
        {
            return new DevelopmentConfigResource
            {
                MetadataSource = configService.MetadataSource,
                HardcoverApiToken = HardcoverTokenResolver.MaskToken(HardcoverTokenResolver.ResolveToken(configService)),
                HardcoverApiKeyFromEnv = HardcoverTokenResolver.TokenFromEnvironment,
                ConsoleLogLevel = model.ConsoleLogLevel,
                LogSql = model.LogSql,
                LogRotate = model.LogRotate,
                FilterSentryEvents = model.FilterSentryEvents
            };
        }
    }
}
