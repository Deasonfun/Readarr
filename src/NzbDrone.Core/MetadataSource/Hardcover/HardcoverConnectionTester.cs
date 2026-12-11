using NLog;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public interface IHardcoverConnectionTester
    {
        HardcoverConnectionTestResult Test();
    }

    public class HardcoverConnectionTestResult
    {
        public bool Ok { get; set; }
        public int? StatusCode { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Cheap connectivity probe for the development settings page. It runs one capped GraphQL
    /// query through the ordinary <see cref="IHardcoverClient"/> path, so the shared rate limiter
    /// paces it exactly like a real lookup, and it never echoes the token.
    /// </summary>
    public class HardcoverConnectionTester : IHardcoverConnectionTester
    {
        // Any id works: the query returns at most one row. An empty result still proves that
        // the token was accepted and a GraphQL payload came back, so a missing row is not a
        // failure.
        public const int KnownAuthorId = 1;

        private readonly IHardcoverClient _client;
        private readonly Logger _logger;

        public HardcoverConnectionTester(IHardcoverClient client, Logger logger)
        {
            _client = client;
            _logger = logger;
        }

        public HardcoverConnectionTestResult Test()
        {
            try
            {
                _client.ExecuteAsync<HardcoverProxy.HardcoverAuthorList>(
                    HardcoverProxy.AuthorQuery,
                    new { id = KnownAuthorId }).GetAwaiter().GetResult();

                return new HardcoverConnectionTestResult
                {
                    Ok = true,
                    StatusCode = 200,
                    Message = "OK - Hardcover accepted the GraphQL request (HTTP 200)"
                };
            }
            catch (HardcoverException ex) when (ex.IsRateLimited)
            {
                _logger.Warn("Hardcover connection test was rate limited: {0}", ex.Message);

                return new HardcoverConnectionTestResult
                {
                    Ok = false,
                    StatusCode = ex.StatusCode,
                    Message = "Rate limited - " + ex.Message
                };
            }
            catch (HardcoverException ex)
            {
                _logger.Warn("Hardcover connection test failed: {0}", ex.Message);

                return new HardcoverConnectionTestResult
                {
                    Ok = false,
                    StatusCode = ex.StatusCode,
                    Message = ex.StatusCode.HasValue
                        ? "Failed - HTTP status " + ex.StatusCode.Value + ": " + ex.Message
                        : "Failed - " + ex.Message
                };
            }
        }
    }
}
