using System.Threading;
using System.Threading.Tasks;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public interface IHardcoverClient
    {
        /// <summary>
        /// Executes a GraphQL query against the configured Hardcover endpoint and deserialises
        /// the response's `data` property into <typeparamref name="T"/>.
        /// </summary>
        /// <remarks>
        /// <paramref name="cancellationToken"/> is honoured between retry attempts and while the
        /// shared rate limiter paces or cools down, but it does not cancel an in-flight HTTP request:
        /// IHttpClient.ExecuteAsync exposes no CancellationToken overload. A cancellation issued
        /// mid-request still waits out that request's timeout (or the remainder of the retry
        /// sequence) before the OperationCanceledException surfaces. Consumers must not assume
        /// prompt mid-request cancellation.
        /// </remarks>
        Task<T> ExecuteAsync<T>(string query, object variables, CancellationToken cancellationToken = default)
            where T : class;
    }
}
