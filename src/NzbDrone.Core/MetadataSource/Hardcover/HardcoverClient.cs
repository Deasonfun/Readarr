using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public class HardcoverClient : IHardcoverClient
    {
        public const string Endpoint = "https://api.hardcover.app/v1/graphql";

        private const int MaxAttempts = 3;
        private const int RateLimitedStatusCode = 429;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private readonly IConfigService _configService;
        private readonly IHttpClient _httpClient;
        private readonly IHardcoverRateLimiter _rateLimiter;
        private readonly Logger _logger;

        public HardcoverClient(IConfigService configService, IHttpClient httpClient, IHardcoverRateLimiter rateLimiter, Logger logger)
        {
            _configService = configService;
            _httpClient = httpClient;
            _rateLimiter = rateLimiter;
            _logger = logger;
        }

        public async Task<T> ExecuteAsync<T>(string query, object variables, CancellationToken cancellationToken = default)
            where T : class
        {
            var token = ResolveToken();

            _logger.Debug("Hardcover GraphQL {0} to {1}", QueryLabel(query), Endpoint);

            for (var attempt = 1; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var response = await SendAsync(BuildRequest(token, query, variables), cancellationToken);
                var status = (int)response.StatusCode;

                if (status == RateLimitedStatusCode)
                {
                    // Honour what the server says: parse Retry-After / RateLimit into a
                    // bucket-wide cooldown, then retry through the limiter (Acquire waits out
                    // the cooldown, so every caller queues). No blind delays. MaxAttempts is
                    // the hard ceiling on retries.
                    var window = ParseCooldownWindowSafely(response.Headers);
                    var horizon = _rateLimiter.EnterCooldown(window);

                    if (attempt >= MaxAttempts)
                    {
                        throw HardcoverException.RateLimited("Hardcover rate limited the request after " + MaxAttempts + " attempts; retry horizon " +
                            horizon.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC", RateLimitedStatusCode);
                    }

                    continue;
                }

                if (status < 200 || status >= 300)
                {
                    throw new HardcoverException("Hardcover request failed with HTTP status " + status, status);
                }

                return ParseData<T>(response);
            }
        }

        private TimeSpan? ParseCooldownWindowSafely(HttpHeader headers)
        {
            // The parser is bounds-checked, but a 429 must never escape as an unexpected
            // arithmetic exception: a null window still puts the bucket into its default
            // cooldown, so every caller waits instead of hammering the API.
            try
            {
                return HardcoverRateLimitParser.ParseCooldownWindow(headers, _rateLimiter.UtcNow);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Fixed text only: headers can carry account identifiers. Cancellation is not a
                // parse failure: it must surface instead of quietly downgrading to the default.
                _logger.Debug("Hardcover rate-limit hint could not be parsed ({0}); using the default cooldown", ex.GetType().Name);
                return null;
            }
        }

        private string ResolveToken()
        {
            // Read on every request, never captured at construction: a token saved in the UI (or
            // an env var change picked up by a restarted container) takes effect on the next
            // request instead of requiring a restart.
            var token = HardcoverTokenResolver.ResolveToken(_configService);

            if (string.IsNullOrWhiteSpace(token))
            {
                throw new HardcoverException("Hardcover API token is not configured; set the HardcoverApiToken application setting or the " + HardcoverTokenResolver.EnvironmentVariable + " environment variable");
            }

            return token;
        }

        private static HttpRequest BuildRequest(string token, string query, object variables)
        {
            var request = new HttpRequest(Endpoint)
            {
                Method = HttpMethod.Post,
                RequestTimeout = TimeSpan.FromSeconds(30),
                AllowAutoRedirect = false,
                LogHttpError = false,
                LogResponseContent = false,
                SuppressHttpError = true,
                ContentSummary = "hardcover graphql request"
            };

            request.Headers.Set("Authorization", "Bearer " + token);
            request.Headers.Accept = "application/json";
            request.Headers.ContentType = "application/json";
            request.SetContent(JsonSerializer.Serialize(new { query, variables = variables ?? new { } }, JsonOptions));

            return request;
        }

        private async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            // Every outbound GraphQL POST funnels through this single send method, so pacing
            // here structurally covers all call paths: a page lookup during a burst queues
            // like anything else. Acquire is deliberately outside the try below so budget
            // and cancellation exceptions are not re-wrapped as transport failures. The
            // caller's token is threaded through so a request blocked waiting for a token or
            // sitting in a cooldown is cancelled promptly instead of running out the bucket.
            _rateLimiter.Acquire(cancellationToken);

            try
            {
                return await _httpClient.ExecuteAsync(request);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Never propagate transport exceptions containing request headers or response bodies.
                // The message stays fixed text plus the exception type name and, for WebException, its
                // status; the caught exception is preserved as InnerException for diagnostics.
                var cause = ex.GetType().Name;
                if (ex is WebException webException)
                {
                    cause += ", status " + webException.Status;
                }

                throw new HardcoverException("Hardcover request failed; verify connectivity and API token configuration (" + cause + ")", ex);
            }
        }

        private static T ParseData<T>(HttpResponse response)
            where T : class
        {
            GraphQlEnvelope<T> envelope;

            try
            {
                envelope = JsonSerializer.Deserialize<GraphQlEnvelope<T>>(response.Content, JsonOptions);
            }
            catch (JsonException)
            {
                // Fixed message only: deserialization errors can echo fragments of the response content.
                throw new HardcoverException("Hardcover returned a malformed GraphQL response");
            }
            catch (ArgumentNullException)
            {
                throw new HardcoverException("Hardcover returned an empty GraphQL response");
            }

            if (envelope != null && envelope.Errors != null && envelope.Errors.Count > 0)
            {
                var messages = string.Join("; ", envelope.Errors.Select(error => error.Message));
                throw new HardcoverException("Hardcover returned errors: " + messages);
            }

            var data = envelope?.Data;
            if (data == null)
            {
                // Fixed message only: response content and headers must never reach the exception.
                throw new HardcoverException("Hardcover returned a GraphQL response with no data");
            }

            return data;
        }

        private static string QueryLabel(string query)
        {
            var match = Regex.Match(query ?? string.Empty, @"(?:query|mutation|subscription)\s+([A-Za-z_][A-Za-z0-9_]*)");
            return match.Success ? match.Groups[1].Value : "graphql";
        }

        private class GraphQlEnvelope<T>
        {
            public T Data { get; set; }
            public List<GraphQLError> Errors { get; set; }
        }

        private class GraphQLError
        {
            public string Message { get; set; }
        }
    }
}
