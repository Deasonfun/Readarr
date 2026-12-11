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
        // Sanity bound for every server hint (Retry-After delta-seconds, Retry-After
        // HTTP-date, and RateLimit reset): values above this are treated as unparseable
        // (likely epoch timestamps, which are ambiguous with delta-seconds) rather than
        // parking the process-wide client for weeks.
        private static readonly TimeSpan MaxResetWindow = TimeSpan.FromHours(24);

        private static readonly Regex ResetParameter = new Regex(@"reset\s*=\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MultipleSpaces = new Regex(@"\s+", RegexOptions.Compiled);

        // The three wire formats RFC 7231 allows for an HTTP-date. Matched exactly: a loose
        // DateTimeOffset.TryParse also accepts things like "1.5" or "Jan 2" (month/day
        // numerics), which would turn a malformed fractional delta into a multi-hour
        // cooldown on the process-wide bucket.
        private static readonly string[] HttpDateFormats =
        {
            "ddd, dd MMM yyyy HH:mm:ss 'GMT'",   // RFC 1123, e.g. "Thu, 01 Jan 2026 12:00:30 GMT"
            "dddd, dd-MMM-yy HH:mm:ss 'GMT'",    // RFC 850,   e.g. "Thursday, 01-Jan-26 12:00:30 GMT"
            "ddd MMM d HH:mm:ss yyyy"            // asctime,   e.g. "Thu Jan  1 12:00:30 2026"
        };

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
                if (seconds <= 0)
                {
                    return TimeSpan.Zero;
                }

                // Reject epoch-scale values before converting: this also keeps an absurd
                // header from throwing ArgumentOutOfRangeException out of TimeSpan.
                return seconds > MaxResetWindow.TotalSeconds ? (TimeSpan?)null : TimeSpan.FromSeconds(seconds);
            }

            // HTTP-date form, e.g. "Wed, 21 Oct 2015 07:28:00 GMT". Only the three formats
            // RFC 7231 permits are accepted; anything else (a fractional delta such as "1.5",
            // "Jan 2", ...) is unparseable and falls through to the RateLimit hint.
            if (TryParseHttpDate(value, out var date))
            {
                var delta = date - nowUtc;
                if (delta <= TimeSpan.Zero)
                {
                    return TimeSpan.Zero;
                }

                return delta > MaxResetWindow ? (TimeSpan?)null : delta;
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

                // Bound before converting: TimeSpan.FromSeconds throws OverflowException for
                // anything past ~292 million years, and the range check after the conversion
                // could never reject a value that throws on the way in.
                if (resetSeconds < 0 || resetSeconds > (long)MaxResetWindow.TotalSeconds)
                {
                    continue;
                }

                return TimeSpan.FromSeconds(resetSeconds);
            }

            return null;
        }

        private static bool TryParseHttpDate(string value, out DateTime dateUtc)
        {
            // Date stamps from a header are always UTC; parse as such and normalise so the
            // subtraction in the caller cannot mix in the local offset.
            if (TryParseExactUtc(value, out dateUtc))
            {
                return true;
            }

            // asctime pads the day field ("Thu Jan  1 ..."), so a single space in the format
            // string does not match the wire form. Collapsing whitespace cannot make a
            // non-date parse: the formats remain exact.
            var collapsed = MultipleSpaces.Replace(value, " ");
            if (collapsed != value && TryParseExactUtc(collapsed, out dateUtc))
            {
                return true;
            }

            dateUtc = default;
            return false;
        }

        private static bool TryParseExactUtc(string value, out DateTime dateUtc)
        {
            if (DateTime.TryParseExact(
                    value,
                    HttpDateFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed))
            {
                dateUtc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
                return true;
            }

            dateUtc = default;
            return false;
        }

        private static string GetFirstValue(HttpHeader headers, string name)
        {
            // GetValues rather than GetSingleValue: duplicate headers from a proxy must not
            // throw on lookup.
            return headers.GetValues(name)?.FirstOrDefault();
        }
    }
}
