using System;
using System.Threading;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    /// <summary>
    /// Process-wide pacing for Hardcover GraphQL requests, shared by every proxy instance
    /// (registered as a singleton). Keeps the client under the upstream free-tier caps
    /// (60 requests/minute, burst 10, 5000/day).
    /// </summary>
    public interface IHardcoverRateLimiter
    {
        /// <summary>
        /// The limiter's clock. Callers use it to convert absolute server hints (HTTP-date
        /// Retry-After, epoch RateLimit reset) into relative windows.
        /// </summary>
        DateTime UtcNow { get; }

        /// <summary>
        /// Blocks until the request may be sent, honouring the token bucket, any active
        /// server-directed cooldown, and the daily request budget. Throws
        /// <see cref="HardcoverException"/> when the daily budget is exhausted and
        /// <see cref="OperationCanceledException"/> when the token is cancelled.
        /// </summary>
        void Acquire(CancellationToken cancellationToken = default);

        /// <summary>
        /// Puts the shared bucket into a cooldown for at least the indicated window so every
        /// queued and in-flight caller waits. A null or non-positive window floors to one full
        /// 60-second upstream window rather than retrying blind. Returns the cooldown horizon (UTC).
        /// </summary>
        DateTime EnterCooldown(TimeSpan? window);
    }
}
