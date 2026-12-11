using System;
using NzbDrone.Core.MetadataSource.Hardcover;

namespace NzbDrone.Core.Test.MetadataSource.Hardcover
{
    /// <summary>
    /// Deterministic clock for limiter fixtures: <see cref="Advance"/> moves fake time and
    /// raises <see cref="IHardcoverClock.Advanced"/> so blocking Acquire waiters re-evaluate
    /// without sleeping.
    /// </summary>
    internal class FakeHardcoverClock : IHardcoverClock
    {
        private readonly object _sync = new object();
        private DateTime _now;

        public FakeHardcoverClock(DateTime startUtc)
        {
            _now = startUtc;
        }

        public event EventHandler Advanced;

        public DateTime UtcNow
        {
            get
            {
                lock (_sync)
                {
                    return _now;
                }
            }
        }

        public void Advance(TimeSpan delta)
        {
            lock (_sync)
            {
                _now = _now.Add(delta);
            }

            Advanced?.Invoke(this, EventArgs.Empty);
        }
    }
}
