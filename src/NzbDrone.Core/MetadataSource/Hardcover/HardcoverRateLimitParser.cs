using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NzbDrone.Common.Http;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    /// <summary>
    /// Parses server rate-limit hints (Retry-After, RateLimit) into a cooldown window.
    /// Internal: exercised directly by fixtures and used by HardcoverClient on 429.
    /// </summary>
    internal static class HardcoverRateLimitParser
    {
        // Sanity bound for RateLimit reset parameters: values above this are treated as
        // unparseable (likely epoch timestamps, which are ambiguous with delta-seconds)
        // rather than parking the client for weeks.
        private static readonly TimeSpan MaxResetWindow = TimeSpan.FromHours(24);

        private static readonly Regex ResetParameter = new Regex(@"reset\s*=\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static TimeSpan? ParseCooldownWindow(HttpHeader headers, DateTime nowUtc)
        {
            if (headers == null)
            {
                return null;
            }

            var window = ParseRetryAfter(GetFirstValue(headers, "Retry-After"), nowUtc);
            if (window.HasValue)
            {
                return window;
            }

            return ParseRateLimitReset(headers, nowUtc);
        }

        private static TimeSpan? ParseRetryAfter(string value, DateTime nowUtc)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            value = value.Trim();

            // delta-seconds form, e.g. "12".
            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            {
                return seconds <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(seconds);
            }

            // HTTP-date form, e.g. "Wed, 21 Oct 2015 07:28:00 GMT".
            if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
            {
                var delta = date.UtcDateTime - nowUtc;
                return delta <= TimeSpan.Zero ? TimeSpan.Zero : delta;
            }

            return null;
        }

        private static TimeSpan? ParseRateLimitReset(HttpHeader headers, DateTime nowUtc)
        {
            // The RateLimit header carries parameters such as "limit=60, remaining=0, reset=7";
            // reset is read as delta-seconds. A bare delta-seconds on X-RateLimit-Reset is also
            // accepted; epoch values are rejected by the MaxResetWindow sanity bound.
            foreach (var name in new[] { "RateLimit", "X-RateLimit-Reset", "RateLimit-Reset" })
            {
                var value = GetFirstValue(headers, name);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                long resetSeconds;
                var match = ResetParameter.Match(value);
                if (match.Success)
                {
                    if (!long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out resetSeconds))
                    {
                        continue;
                    }
                }
                else if (!long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out resetSeconds))
                {
                    continue;
                }

                var window = TimeSpan.FromSeconds(resetSeconds);
                if (window >= TimeSpan.Zero && window <= MaxResetWindow)
                {
                    return window;
                }
            }

            return null;
        }

        private static string GetFirstValue(HttpHeader headers, string name)
        {
            // GetValues rather than GetSingleValue: duplicate headers from a proxy must not
            // throw on lookup.
            return headers.GetValues(name)?.FirstOrDefault();
        }
    }
}
