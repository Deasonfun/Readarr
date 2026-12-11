using System;
using NzbDrone.Core.Configuration;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    /// <summary>
    /// Single source of truth for the Hardcover API token. The client and the development
    /// settings resource both resolve through here, so what the UI reports and what goes on
    /// the wire can never diverge.
    /// </summary>
    /// <remarks>
    /// Precedence: the READARR_HARDCOVER_API_KEY environment variable wins over the value
    /// stored in the config store. That lets an operator pin the token outside the UI, and the
    /// settings resource surfaces the precedence so an edit there does not look effective.
    /// The token is read on every call and never captured in a field, so a changed token takes
    /// effect on the next request without a restart.
    /// </remarks>
    public static class HardcoverTokenResolver
    {
        public const string EnvironmentVariable = "READARR_HARDCOVER_API_KEY";

        // Fixed mask returned instead of the secret. A token is never sent to a client.
        public const string Mask = "********";

        /// <summary>
        /// The token that will actually be sent to Hardcover: the environment variable when it
        /// is set and non-blank, otherwise the stored configuration value.
        /// </summary>
        public static string ResolveToken(IConfigService configService)
        {
            var environmentToken = Environment.GetEnvironmentVariable(EnvironmentVariable);

            if (!string.IsNullOrWhiteSpace(environmentToken))
            {
                return environmentToken.Trim();
            }

            var storedToken = configService?.HardcoverApiToken;

            return string.IsNullOrWhiteSpace(storedToken) ? string.Empty : storedToken.Trim();
        }

        /// <summary>
        /// True when the environment variable is set and therefore wins over any UI value.
        /// </summary>
        public static bool TokenFromEnvironment => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable));

        /// <summary>
        /// An unset token renders as an empty string (so the field looks blank) and a set token
        /// renders as the fixed mask.
        /// </summary>
        public static string MaskToken(string token)
        {
            return string.IsNullOrWhiteSpace(token) ? string.Empty : Mask;
        }

        public static bool IsMask(string value)
        {
            return string.Equals(value, Mask, StringComparison.Ordinal);
        }

        /// <summary>
        /// Turns a submitted field value into the value to persist. A missing field or the mask
        /// means "keep what is stored": the UI only ever sees the mask, so it posts it back on
        /// every save and none of those saves may overwrite a real key. An empty value is an
        /// explicit clear.
        /// </summary>
        public static string NormalizeSubmittedToken(string submitted, string stored)
        {
            if (submitted == null || IsMask(submitted))
            {
                return stored ?? string.Empty;
            }

            return submitted.Trim();
        }
    }
}
