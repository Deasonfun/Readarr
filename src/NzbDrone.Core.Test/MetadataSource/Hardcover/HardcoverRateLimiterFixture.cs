using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using NLog;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.MetadataSource.Hardcover;

namespace NzbDrone.Core.Test.MetadataSource.Hardcover
{
    /// <summary>
    /// Limiter behaviour under an injected clock: the fixture never sleeps, it moves fake
    /// time and asserts who blocks and who proceeds.
    /// </summary>
    [TestFixture]
    public class HardcoverRateLimiterFixture
    {
        private static readonly DateTime Epoch = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Generous upper bounds for the bounded waits below; the limiter itself never sleeps,
        // these only give a background waiter time to observe a clock-advance pulse.
        private static readonly TimeSpan BlockedProbe = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan CompletedProbe = TimeSpan.FromSeconds(1);

        private FakeHardcoverClock _clock;
        private Logger _logger;

        [SetUp]
        public void Setup()
        {
            _clock = new FakeHardcoverClock(Epoch);
            _logger = LogManager.GetLogger(nameof(HardcoverRateLimiterFixture));
        }

        private HardcoverRateLimiter CreateLimiter(int requestsPerMinute = 50, int dailyRequestLimit = 5000)
        {
            var config = new Mock<IConfigService>();
            config.Setup(c => c.HardcoverRequestsPerMinute).Returns(requestsPerMinute);
            config.Setup(c => c.HardcoverDailyRequestLimit).Returns(dailyRequestLimit);

            return new HardcoverRateLimiter(config.Object, _clock, _logger);
        }

        [Test]
        public void fresh_bucket_serves_burst_plus_one_refill_then_blocks_the_twelfth()
        {
            var limiter = CreateLimiter();

            // Burst: the bucket is seeded with the upstream capacity of 10.
            for (var i = 0; i < 10; i++)
            {
                limiter.Acquire();
            }

            // One minute of idle would be 50, but exactly one token refills per 1.2 s at 50/min.
            _clock.Advance(TimeSpan.FromSeconds(1.2));
            limiter.Acquire();

            var twelfth = Task.Run(() => limiter.Acquire());
            Assert.That(twelfth.Wait(BlockedProbe), Is.False, "the twelfth acquisition must block with the bucket drained");

            _clock.Advance(TimeSpan.FromSeconds(1.2));
            Assert.That(twelfth.Wait(CompletedProbe), Is.True, "the twelfth acquisition must proceed once a token refills");
        }

        [Test]
        public void one_minute_of_refill_serves_fifty_acquisitions_then_blocks_the_fifty_first()
        {
            var limiter = CreateLimiter();

            for (var i = 0; i < 10; i++)
            {
                limiter.Acquire();
            }

            _clock.Advance(TimeSpan.FromMinutes(1));

            for (var i = 0; i < 50; i++)
            {
                limiter.Acquire();
            }

            var fiftyFirst = Task.Run(() => limiter.Acquire());
            Assert.That(fiftyFirst.Wait(BlockedProbe), Is.False, "the fifty-first acquisition must block with the minute fully spent");

            _clock.Advance(TimeSpan.FromSeconds(1.2));
            Assert.That(fiftyFirst.Wait(CompletedProbe), Is.True);
        }

        [Test]
        public void configured_rate_above_the_upstream_cap_is_clamped()
        {
            // 999/min must clamp to 60/min: one token per second, not 16.65 per second.
            var limiter = CreateLimiter(requestsPerMinute: 999);

            for (var i = 0; i < 10; i++)
            {
                limiter.Acquire();
            }

            _clock.Advance(TimeSpan.FromSeconds(1.05));
            limiter.Acquire();

            var twelfth = Task.Run(() => limiter.Acquire());
            Assert.That(twelfth.Wait(BlockedProbe), Is.False, "an unclamped rate would have served the twelfth acquisition immediately");

            _clock.Advance(TimeSpan.FromSeconds(1));
            Assert.That(twelfth.Wait(CompletedProbe), Is.True);
        }

        [Test]
        public void missing_configuration_falls_back_to_the_documented_defaults()
        {
            // Unconfigured int settings read as 0; the limiter must default to 50/min.
            var limiter = CreateLimiter(requestsPerMinute: 0, dailyRequestLimit: 0);

            for (var i = 0; i < 10; i++)
            {
                limiter.Acquire();
            }

            _clock.Advance(TimeSpan.FromSeconds(1.2));
            limiter.Acquire();

            var eleventh = Task.Run(() => limiter.Acquire());
            Assert.That(eleventh.Wait(BlockedProbe), Is.False);

            _clock.Advance(TimeSpan.FromSeconds(1.2));
            Assert.That(eleventh.Wait(CompletedProbe), Is.True);
        }

        [Test]
        public void cooldown_makes_the_next_acquisition_wait_at_least_the_window()
        {
            var limiter = CreateLimiter();

            var horizon = limiter.EnterCooldown(TimeSpan.FromSeconds(12));

            Assert.That(horizon, Is.EqualTo(Epoch.AddSeconds(12)));

            var acquisition = Task.Run(() => limiter.Acquire());
            Assert.That(acquisition.Wait(BlockedProbe), Is.False);

            _clock.Advance(TimeSpan.FromSeconds(11));
            Assert.That(acquisition.Wait(BlockedProbe), Is.False, "the cooldown must hold for at least the indicated window");

            _clock.Advance(TimeSpan.FromSeconds(1));
            Assert.That(acquisition.Wait(CompletedProbe), Is.True);
        }

        [Test]
        public void enter_cooldown_without_a_usable_hint_floors_at_one_full_upstream_window()
        {
            // A headerless 429 must not retry inside the same 60-second upstream budget: the
            // old one-refill-interval (1.2 s) fallback let all three attempts burn the window.
            var limiter = CreateLimiter();

            var horizon = limiter.EnterCooldown(null);
            Assert.That(horizon - _clock.UtcNow, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(60)), "a null hint must cooldown for a full upstream window");

            var acquisition = Task.Run(() => limiter.Acquire());
            Assert.That(acquisition.Wait(BlockedProbe), Is.False);

            _clock.Advance(TimeSpan.FromSeconds(59));
            Assert.That(acquisition.Wait(BlockedProbe), Is.False, "the fallback cooldown must hold for the whole 60s window");

            _clock.Advance(TimeSpan.FromSeconds(1));
            Assert.That(acquisition.Wait(CompletedProbe), Is.True, "the caller must proceed once the full window has elapsed");
        }

        [Test]
        public void enter_cooldown_honours_a_usable_hint_below_the_floor()
        {
            // The 60 s floor applies only to unusable hints; a server-supplied short Retry-After
            // is still honoured literally.
            var limiter = CreateLimiter();

            var horizon = limiter.EnterCooldown(TimeSpan.FromSeconds(5));

            Assert.That(horizon, Is.EqualTo(Epoch.AddSeconds(5)));
        }

        [Test]
        public void cooldown_gates_already_queued_callers()
        {
            var limiter = CreateLimiter();

            for (var i = 0; i < 10; i++)
            {
                limiter.Acquire();
            }

            var queued = Task.Run(() => limiter.Acquire());
            Assert.That(queued.Wait(TimeSpan.FromMilliseconds(50)), Is.False, "the caller must be waiting for a refill token");

            // A server 429 arrives while the caller is already queued.
            limiter.EnterCooldown(TimeSpan.FromSeconds(12));

            _clock.Advance(TimeSpan.FromSeconds(2));
            Assert.That(queued.Wait(BlockedProbe), Is.False, "the cooldown must gate queued callers even though a token refilled");

            _clock.Advance(TimeSpan.FromSeconds(10));
            Assert.That(queued.Wait(CompletedProbe), Is.True, "the caller must proceed once the cooldown has fully elapsed");
        }

        [Test]
        public void daily_budget_exhausted_throws_on_the_limit_first_request_and_resets_at_utc_midnight()
        {
            // Mid-day start so the UTC-midnight rollover is unambiguous.
            _clock = new FakeHardcoverClock(new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
            var limiter = CreateLimiter();

            // 5000 acquisitions at 50/min: advance 12 s (10 tokens) after every 10 requests.
            for (var i = 1; i <= 5000; i++)
            {
                limiter.Acquire();

                if (i % 10 == 0)
                {
                    _clock.Advance(TimeSpan.FromSeconds(12));
                }
            }

            var exception = Assert.Throws<HardcoverException>(() => limiter.Acquire());
            Assert.That(exception.Message, Does.Contain("daily request budget exhausted"));

            // Roll past UTC midnight: the counter resets and requests flow again.
            _clock.Advance(TimeSpan.FromHours(11));
            Assert.DoesNotThrow(() => limiter.Acquire());
        }

        [Test]
        public void budget_warning_is_issued_once_at_eighty_percent()
        {
            var limiter = CreateLimiter(dailyRequestLimit: 100);

            for (var i = 1; i <= 100; i++)
            {
                limiter.Acquire();

                if (i % 10 == 0)
                {
                    _clock.Advance(TimeSpan.FromSeconds(12));
                }
            }

            Assert.That(limiter.BudgetWarningsIssued, Is.EqualTo(1), "the 80% warning must be issued exactly once per UTC day");

            Assert.Throws<HardcoverException>(() => limiter.Acquire());
            Assert.That(limiter.BudgetWarningsIssued, Is.EqualTo(1));

            // The warning flag resets with the daily counter: the next day warns again.
            _clock.Advance(TimeSpan.FromHours(24));

            for (var i = 1; i <= 80; i++)
            {
                limiter.Acquire();

                if (i % 10 == 0)
                {
                    _clock.Advance(TimeSpan.FromSeconds(12));
                }
            }

            Assert.That(limiter.BudgetWarningsIssued, Is.EqualTo(2));
        }

        [Test]
        public void acquire_honours_cancellation_while_waiting()
        {
            var limiter = CreateLimiter();

            for (var i = 0; i < 10; i++)
            {
                limiter.Acquire();
            }

            using var cancellation = new CancellationTokenSource();
            var waiting = Task.Run(() =>
            {
                Assert.Throws<OperationCanceledException>(() => limiter.Acquire(cancellation.Token));
            });

            Assert.That(waiting.Wait(TimeSpan.FromMilliseconds(50)), Is.False, "the acquisition must still be waiting");
            cancellation.Cancel();

            Assert.That(waiting.Wait(CompletedProbe), Is.True, "cancellation must be observed within a bounded wait slice");
        }

        [Test]
        public void fixture_never_sleeps_and_completes_quickly()
        {
            // Safety net for the "under two seconds" acceptance criterion: a fresh limiter
            // plus one blocked-then-released acquisition stays far below the budget.
            var stopwatch = Stopwatch.StartNew();
            var limiter = CreateLimiter();

            for (var i = 0; i < 10; i++)
            {
                limiter.Acquire();
            }

            var blocked = Task.Run(() => limiter.Acquire());
            Assert.That(blocked.Wait(BlockedProbe), Is.False);

            _clock.Advance(TimeSpan.FromSeconds(1.2));
            Assert.That(blocked.Wait(CompletedProbe), Is.True);

            stopwatch.Stop();
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
        }
    }
}
