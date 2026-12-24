using System;
using NzbDrone.Common.Exceptions;

namespace NzbDrone.Core.Exceptions
{
    public class BookRequestBadGatewayException : NzbDroneException
    {
        public BookRequestBadGatewayException(string message)
            : base(message)
        {
        }

        public BookRequestBadGatewayException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
