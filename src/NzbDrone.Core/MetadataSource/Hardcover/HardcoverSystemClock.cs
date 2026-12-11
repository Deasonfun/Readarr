using System;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    /// <summary>
    /// Real-time clock. The Advanced event is intentionally inert: production waiters use
    /// bounded Monitor.Wait timeouts rather than being poked by the clock.
    /// </summary>
    public class HardcoverSystemClock : IHardcoverClock
    {
        public event EventHandler Advanced
        {
            add
            {
            }

            remove
            {
            }
        }

        public DateTime UtcNow => DateTime.UtcNow;
    }
}
