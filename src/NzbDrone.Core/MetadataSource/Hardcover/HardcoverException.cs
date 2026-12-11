using System;
using NzbDrone.Common.Exceptions;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public class HardcoverException : NzbDroneException
    {
        public int? StatusCode { get; private set; }

        /// <summary>
        /// True when the failure was a rate limit (a 429 the retry sequence could not outlast,
        /// or the local daily budget ceiling). Callers use it to report a rate-limit message
        /// instead of a generic transport/HTTP error.
        /// </summary>
        public bool IsRateLimited { get; private set; }

        public HardcoverException(string message)
            : base(message)
        {
        }

        public HardcoverException(string message, int statusCode)
            : base(message)
        {
            StatusCode = statusCode;
        }

        public HardcoverException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public static HardcoverException RateLimited(string message, int? statusCode = null)
        {
            return new HardcoverException(message)
            {
                StatusCode = statusCode,
                IsRateLimited = true
            };
        }
    }
}
