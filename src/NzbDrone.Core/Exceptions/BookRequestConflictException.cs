using System;
using NzbDrone.Common.Exceptions;

namespace NzbDrone.Core.Exceptions
{
    public class BookRequestConflictException : NzbDroneException
    {
        public BookRequestConflictException(string message)
            : base(message)
        {
        }

        public BookRequestConflictException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
