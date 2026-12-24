using System;
using NzbDrone.Common.Exceptions;

namespace NzbDrone.Core.Exceptions
{
    public class BookRequestValidationException : NzbDroneException
    {
        public BookRequestValidationException(string message)
            : base(message)
        {
        }

        public BookRequestValidationException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
