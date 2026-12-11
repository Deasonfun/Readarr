using System;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.MetadataSource.Hardcover;

namespace NzbDrone.Core.Test.MetadataSource.Hardcover
{
    [TestFixture]
    public class HardcoverRateLimitParserFixture
    {
        private static readonly DateTime Now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        private static HttpHeader Headers(params (string Name, string Value)[] values)
        {
            var headers = new HttpHeader();

            foreach (var (name, value) in values)
            {
                headers[name] = value;
            }

            return headers;
        }

        [Test]
        public void retry_after_delta_seconds_parses()
        {
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "12")), Now);

            Assert.That(window, Is.EqualTo(TimeSpan.FromSeconds(12)));
        }

        [Test]
        public void retry_after_http_date_parses()
        {
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "Thu, 01 Jan 2026 12:00:30 GMT")), Now);

            Assert.That(window, Is.EqualTo(TimeSpan.FromSeconds(30)));
        }

        [Test]
        public void retry_after_in_the_past_is_zero()
        {
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "Thu, 01 Jan 2026 11:59:30 GMT")), Now);

            Assert.That(window, Is.EqualTo(TimeSpan.Zero));
        }

        [Test]
        public void retry_after_negative_seconds_is_zero()
        {
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "-5")), Now);

            Assert.That(window, Is.EqualTo(TimeSpan.Zero));
        }

        [Test]
        public void rate_limit_reset_parameter_parses()
        {
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("RateLimit", "limit=60, remaining=0, reset=7")), Now);

            Assert.That(window, Is.EqualTo(TimeSpan.FromSeconds(7)));
        }

        [Test]
        public void bare_rate_limit_reset_seconds_parse()
        {
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("X-RateLimit-Reset", "9")), Now);

            Assert.That(window, Is.EqualTo(TimeSpan.FromSeconds(9)));
        }

        [Test]
        public void epoch_like_reset_values_are_rejected_rather_than_parking_the_client()
        {
            // 1767240000 is an epoch timestamp, not a delta; it must not yield a 56-year window.
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("X-RateLimit-Reset", "1767240000")), Now);

            Assert.That(window, Is.Null);
        }

        [Test]
        public void garbage_headers_return_null()
        {
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "soon")), Now);

            Assert.That(window, Is.Null);
        }

        [Test]
        public void missing_headers_return_null()
        {
            Assert.That(HardcoverRateLimitParser.ParseCooldownWindow(new HttpHeader(), Now), Is.Null);
            Assert.That(HardcoverRateLimitParser.ParseCooldownWindow(null, Now), Is.Null);
        }

        [Test]
        public void retry_after_wins_over_rate_limit()
        {
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "12"), ("RateLimit", "limit=60, remaining=0, reset=3")), Now);

            Assert.That(window, Is.EqualTo(TimeSpan.FromSeconds(12)));
        }

        [Test]
        public void epoch_like_retry_after_is_rejected_rather_than_parking_the_client()
        {
            // Same hazard as the RateLimit path: a 56-year cooldown would wedge the
            // process-wide singleton limiter until restart, so it is treated as unparseable.
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "1767240000")), Now);

            Assert.That(window, Is.Null);
        }

        [Test]
        public void retry_after_http_date_beyond_the_sanity_window_is_rejected()
        {
            // Two days ahead exceeds the 24h MaxResetWindow and must not be honoured literally.
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "Sat, 03 Jan 2026 12:00:00 GMT")), Now);

            Assert.That(window, Is.Null);
        }

        [Test]
        public void oversized_retry_after_falls_back_to_the_rate_limit_hint()
        {
            // The oversized Retry-After is discarded without throwing, and the remaining
            // usable server hint still paces the client.
            var window = HardcoverRateLimitParser.ParseCooldownWindow(
                Headers(("Retry-After", "999999999999999999"), ("RateLimit", "limit=60, remaining=0, reset=7")),
                Now);

            Assert.That(window, Is.EqualTo(TimeSpan.FromSeconds(7)));
        }

        [Test]
        public void oversized_x_rate_limit_reset_is_rejected_without_throwing()
        {
            // 1767240000000 ms is an epoch in milliseconds. Bounding after TimeSpan.FromSeconds
            // threw System.OverflowException out of the 429 handler, so the request was neither
            // cooled down nor retried: the value must be rejected before the conversion.
            Assert.DoesNotThrow(() => HardcoverRateLimitParser.ParseCooldownWindow(Headers(("X-RateLimit-Reset", "1767240000000")), Now));

            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("X-RateLimit-Reset", "1767240000000")), Now);

            Assert.That(window, Is.Null);
        }

        [Test]
        public void oversized_rate_limit_reset_parameter_is_rejected_without_throwing()
        {
            // long.MaxValue-scale value: long.TryParse succeeds, TimeSpan.FromSeconds overflows.
            Assert.DoesNotThrow(() => HardcoverRateLimitParser.ParseCooldownWindow(Headers(("RateLimit", "limit=60, remaining=0, reset=999999999999999999")), Now));

            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("RateLimit", "limit=60, remaining=0, reset=999999999999999999")), Now);

            Assert.That(window, Is.Null);
        }

        [Test]
        public void rate_limit_reset_exactly_at_the_sanity_window_is_honoured()
        {
            var window = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("RateLimit", "limit=60, remaining=0, reset=86400")), Now);

            Assert.That(window, Is.EqualTo(TimeSpan.FromHours(24)));
        }

        [Test]
        public void fractional_retry_after_is_not_treated_as_an_http_date()
        {
            // DateTimeOffset.TryParse read "1.5" as January 5 and "12.5" as December 5, i.e. a
            // fractional delta-seconds hint became a multi-hour cooldown on the shared bucket.
            Assert.That(HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "1.5")), Now), Is.Null);
            Assert.That(HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "12.5")), Now), Is.Null);
        }

        [Test]
        public void non_http_date_shapes_are_rejected()
        {
            // Accepted by DateTimeOffset.TryParse as month/day numerics; neither form is an
            // HTTP-date, so both must be unparseable.
            Assert.That(HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "Jan 2")), Now), Is.Null);
            Assert.That(HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "2026-01-01T12:00:30Z")), Now), Is.Null);
        }

        [Test]
        public void rfc850_and_asctime_dates_parse()
        {
            var rfc850 = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "Thursday, 01-Jan-26 12:00:30 GMT")), Now);
            var asctime = HardcoverRateLimitParser.ParseCooldownWindow(Headers(("Retry-After", "Thu Jan  1 12:00:30 2026")), Now);

            Assert.That(rfc850, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(asctime, Is.EqualTo(TimeSpan.FromSeconds(30)));
        }
    }
}
