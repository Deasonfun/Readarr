using System;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    /// <summary>
    /// Injectable clock for the Hardcover rate limiter so fixtures can drive time
    /// deterministically instead of sleeping.
    /// </summary>
    public interface IHardcoverClock
    {
        DateTime UtcNow { get; }

        /// <summary>
        /// Raised when the clock's current time has advanced. The system clock never raises
        /// it (production waiters rely on bounded Monitor.Wait timeouts computed from real
        /// time); test clocks raise it on advance so blocking waiters re-evaluate against the
        /// new time without sleeping.
        /// </summary>
        event EventHandler Advanced;
    }
}
