using System;
using System.Globalization;
using System.Threading;
using NLog;
using NzbDrone.Core.Configuration;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    /// <summary>
    /// Token bucket pacing every Hardcover GraphQL request below the upstream free-tier caps
    /// (60 requests/minute, burst 10, 5000/day). One bucket is shared process-wide: the
    /// composition root registers the interface as a singleton, so every HardcoverProxy
    /// instance paces through the same bucket.
    /// </summary>
    public class HardcoverRateLimiter : IHardcoverRateLimiter
    {
        // Upstream burst capacity: the bucket is seeded with this many tokens and never
        // seeded above it, so a page lookup during a burst can never exceed what Hardcover
        // itself allows in a burst.
        private const int BucketCapacity = 10;

        // Upstream sustained cap; the configured refill rate is clamped to at most this.
        private const int MaxRequestsPerMinute = 60;

        // Documented defaults used when configuration is absent or nonsensical.
        private const int DefaultRequestsPerMinute = 50;
        private const int DefaultDailyRequestLimit = 5000;

        // Warn once per UTC day at 80% of the daily budget.
        private const double BudgetWarnFraction = 0.8;

        // Upper bound on a single Monitor.Wait so cancellation requests are noticed promptly;
        // waiters re-evaluate bucket state between slices.
        private static readonly TimeSpan MaxWaitSlice = TimeSpan.FromMilliseconds(250);

        // Fallback cooldown when a 429 carries no usable Retry-After/RateLimit hint. One full
        // upstream window, not one refill interval: the free tier allows 60 requests/minute,
        // so a shorter cooldown lets every retry land inside the same exhausted window and the
        // book fails anyway.
        private static readonly TimeSpan HeaderlessCooldownFloor = TimeSpan.FromMinutes(1);

        private readonly object _sync = new object();
        private readonly IConfigService _configService;
        private readonly IHardcoverClock _clock;
        private readonly Logger _logger;

        private double _tokens = BucketCapacity;
        private DateTime _lastRefillUtc;
        private DateTime? _cooldownUntilUtc;
        private int _dailyCount;
        private DateTime _dailyDateUtc;
        private bool _budgetWarned;
        private bool _budgetExhaustedLogged;
        private int _budgetWarningsIssued;

        public HardcoverRateLimiter(IConfigService configService, IHardcoverClock clock, Logger logger)
        {
            _configService = configService;
            _clock = clock;
            _logger = logger;
            _lastRefillUtc = clock.UtcNow;
            _dailyDateUtc = clock.UtcNow.Date;

            clock.Advanced += OnClockAdvanced;
        }

        public DateTime UtcNow => _clock.UtcNow;

        /// <summary>
        /// Time between two refilled tokens at the current configured rate. Exposed so tests
        /// can reason about the refill cadence without duplicating the formula.
        /// </summary>
        public TimeSpan RefillInterval => TimeSpan.FromSeconds(60.0 / RequestsPerMinute);

        /// <summary>
        /// Test seam: number of 80%-of-daily-budget warnings issued over this limiter's
        /// lifetime, so fixtures can assert the warn-once behaviour without capturing logs.
        /// </summary>
        internal int BudgetWarningsIssued => _budgetWarningsIssued;

        public void Acquire(CancellationToken cancellationToken = default)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                lock (_sync)
                {
                    RollOverDailyCounter();
                    Refill();

                    var limit = DailyRequestLimit;
                    if (_dailyCount >= limit)
                    {
                        if (!_budgetExhaustedLogged)
                        {
                            _budgetExhaustedLogged = true;
                            _logger.Warn("Hardcover daily request budget exhausted ({0} requests per UTC day); refusing further requests until UTC midnight", limit);
                        }

                        throw HardcoverException.RateLimited("Hardcover daily request budget exhausted (" + limit + " requests per UTC day)");
                    }

                    // A server-directed cooldown gates every caller, including ones already
                    // queued for a refill token: nobody leaves the bucket early on a 429.
                    if (_cooldownUntilUtc.HasValue && _clock.UtcNow < _cooldownUntilUtc.Value)
                    {
                        WaitSlice(_cooldownUntilUtc.Value - _clock.UtcNow);
                        continue;
                    }

                    if (_tokens >= 1.0)
                    {
                        _tokens -= 1.0;
                        _dailyCount++;
                        MaybeWarnBudgetThreshold(limit);
                        return;
                    }

                    WaitSlice(TimeUntilNextToken());
                }
            }
        }

        public DateTime EnterCooldown(TimeSpan? window)
        {
            var effectiveWindow = window ?? TimeSpan.Zero;
            if (effectiveWindow <= TimeSpan.Zero)
            {
                // No usable hint from the server: wait out a full upstream window rather than
                // retrying inside the same exhausted 60-second budget.
                effectiveWindow = HeaderlessCooldownFloor;
            }

            lock (_sync)
            {
                var horizon = _clock.UtcNow.Add(effectiveWindow);
                if (_cooldownUntilUtc == null || horizon > _cooldownUntilUtc.Value)
                {
                    _cooldownUntilUtc = horizon;
                }

                // A 429 means we are over budget: drain the bucket so queued and in-flight
                // callers all wait at least the indicated window.
                _tokens = 0;

                _logger.Info("Hardcover rate limit cooldown engaged for {0:0.#}s; requests queued until {1} UTC",
                    effectiveWindow.TotalSeconds,
                    _cooldownUntilUtc.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

                Monitor.PulseAll(_sync);

                return _cooldownUntilUtc.Value;
            }
        }

        private void OnClockAdvanced(object sender, EventArgs e)
        {
            // Virtual clocks advance discontinuously; pulse waiters so they re-evaluate
            // against the new time without sleeping.
            lock (_sync)
            {
                Monitor.PulseAll(_sync);
            }
        }

        private void Refill()
        {
            var now = _clock.UtcNow;
            var elapsed = now - _lastRefillUtc;
            if (elapsed <= TimeSpan.Zero)
            {
                return;
            }

            _lastRefillUtc = now;
            var refilled = elapsed.TotalSeconds * RequestsPerMinute / 60.0;

            // Accumulated tokens are bounded at one minute of refill: idle time cannot build
            // an unbounded burst, while a full minute of idle (50 tokens at the default rate)
            // remains available, exactly the upstream per-minute budget.
            _tokens = Math.Min(_tokens + refilled, RequestsPerMinute);
        }

        private TimeSpan TimeUntilNextToken()
        {
            var missing = 1.0 - _tokens;
            return TimeSpan.FromSeconds(missing * 60.0 / RequestsPerMinute);
        }

        private void RollOverDailyCounter()
        {
            var today = _clock.UtcNow.Date;
            if (today == _dailyDateUtc)
            {
                return;
            }

            _dailyDateUtc = today;
            _dailyCount = 0;
            _budgetWarned = false;
            _budgetExhaustedLogged = false;
        }

        private void MaybeWarnBudgetThreshold(int limit)
        {
            if (_budgetWarned || _dailyCount < limit * BudgetWarnFraction)
            {
                return;
            }

            _budgetWarned = true;
            _budgetWarningsIssued++;
            _logger.Warn("Hardcover daily request budget {0:P0} consumed ({1} of {2} requests); pace remaining requests",
                BudgetWarnFraction,
                _dailyCount,
                limit);
        }

        private void WaitSlice(TimeSpan remaining)
        {
            // Called under _sync. Bounded slices keep cancellation responsive; virtual-clock
            // advances pulse the monitor so waiters wake immediately in tests.
            var slice = remaining <= TimeSpan.Zero || remaining > MaxWaitSlice ? MaxWaitSlice : remaining;
            Monitor.Wait(_sync, slice);
        }

        private int RequestsPerMinute
        {
            get
            {
                var configured = _configService.HardcoverRequestsPerMinute;

                // Absent or nonsensical configuration falls back to the documented default;
                // anything above the upstream cap is clamped down to it.
                if (configured <= 0)
                {
                    return DefaultRequestsPerMinute;
                }

                return Math.Min(configured, MaxRequestsPerMinute);
            }
        }

        private int DailyRequestLimit
        {
            get
            {
                var configured = _configService.HardcoverDailyRequestLimit;
                return configured <= 0 ? DefaultDailyRequestLimit : configured;
            }
        }
    }
}
