using System;
using System.Collections.Generic;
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

        private const string TokenEnvironmentVariable = "READARR_HARDCOVER_API_KEY";
        private const int MaxAttempts = 3;
        private const int RateLimitedStatusCode = 429;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static readonly TimeSpan[] RetryDelays = { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) };

        private readonly IConfigService _configService;
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        public HardcoverClient(IConfigService configService, IHttpClient httpClient, Logger logger)
        {
            _configService = configService;
            _httpClient = httpClient;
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

                var response = await SendAsync(BuildRequest(token, query, variables));
                var status = (int)response.StatusCode;

                if (status == RateLimitedStatusCode)
                {
                    if (attempt >= MaxAttempts)
                    {
                        throw new HardcoverException("Hardcover rate limited the request after " + MaxAttempts + " attempts", RateLimitedStatusCode);
                    }

                    await Task.Delay(RetryDelays[attempt - 1], cancellationToken);
                    continue;
                }

                if (status < 200 || status >= 300)
                {
                    throw new HardcoverException("Hardcover request failed with HTTP status " + status, status);
                }

                return ParseData<T>(response);
            }
        }

        private string ResolveToken()
        {
            var token = _configService.HardcoverApiToken;

            if (string.IsNullOrWhiteSpace(token))
            {
                token = Environment.GetEnvironmentVariable(TokenEnvironmentVariable);
            }

            if (string.IsNullOrWhiteSpace(token))
            {
                throw new HardcoverException("Hardcover API token is not configured; set the HardcoverApiToken application setting or the " + TokenEnvironmentVariable + " environment variable");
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

        private async Task<HttpResponse> SendAsync(HttpRequest request)
        {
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
