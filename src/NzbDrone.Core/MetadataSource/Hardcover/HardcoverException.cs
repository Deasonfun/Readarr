using NzbDrone.Common.Exceptions;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public class HardcoverException : NzbDroneException
    {
        public int? StatusCode { get; }

        public HardcoverException(string message)
            : base(message)
        {
        }

        public HardcoverException(string message, int statusCode)
            : base(message)
        {
            StatusCode = statusCode;
        }
    }
}
