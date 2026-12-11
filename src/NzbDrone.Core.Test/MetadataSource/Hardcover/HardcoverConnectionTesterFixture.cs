using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Moq;
using NLog;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.MetadataSource.Hardcover;

namespace NzbDrone.Core.Test.MetadataSource.Hardcover
{
    [TestFixture]
    public class HardcoverConnectionTesterFixture
    {
        private const string TestToken = "test-hardcover-token";

        private Mock<IHttpClient> _http;
        private Mock<IConfigService> _config;
        private FakeHardcoverClock _clock;
        private List<HttpRequest> _requests;
        private string _response;
        private HttpStatusCode _status;
        private HardcoverClient _client;
        private HardcoverConnectionTester _subject;
        private string _previousApiKey;

        [SetUp]
        public void Setup()
        {
            _previousApiKey = Environment.GetEnvironmentVariable(HardcoverTokenResolver.EnvironmentVariable);
            Environment.SetEnvironmentVariable(HardcoverTokenResolver.EnvironmentVariable, null);

            _requests = new List<HttpRequest>();
            _response = "{\"data\":{\"authors\":[]}}";
            _status = HttpStatusCode.OK;

            _config = new Mock<IConfigService>();
            _config.Setup(c => c.HardcoverApiToken).Returns(TestToken);
            _config.Setup(c => c.HardcoverRequestsPerMinute).Returns(50);
            _config.Setup(c => c.HardcoverDailyRequestLimit).Returns(5000);

            _clock = new FakeHardcoverClock(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            _http = new Mock<IHttpClient>();
            _http.Setup(h => h.ExecuteAsync(It.IsAny<HttpRequest>())).Returns<HttpRequest>(r =>
            {
                _requests.Add(r);

                return Task.FromResult(new HttpResponse(r, new HttpHeader(), _response, _status));
            });

            _client = new HardcoverClient(_config.Object, _http.Object, CreateRateLimiter(), LogManager.GetLogger(nameof(HardcoverConnectionTesterFixture)));
            _subject = new HardcoverConnectionTester(_client, LogManager.GetLogger(nameof(HardcoverConnectionTesterFixture)));
        }

        [TearDown]
        public void TearDown()
        {
            Environment.SetEnvironmentVariable(HardcoverTokenResolver.EnvironmentVariable, _previousApiKey);
        }

        private HardcoverRateLimiter CreateRateLimiter()
        {
            return new HardcoverRateLimiter(_config.Object, _clock, LogManager.GetLogger(nameof(HardcoverConnectionTesterFixture)));
        }

        [Test]
        public void successful_request_reports_ok_and_issues_one_query_through_the_client()
        {
            var result = _subject.Test();

            Assert.That(result.Ok, Is.True);
            Assert.That(result.StatusCode, Is.EqualTo(200));
            Assert.That(result.Message, Does.StartWith("OK"));
            Assert.That(_requests, Has.Count.EqualTo(1));
            Assert.That(_requests[0].Url.FullUri, Is.EqualTo(HardcoverClient.Endpoint));
            Assert.That(_requests[0].Headers.GetValues("Authorization"), Is.EqualTo(new[] { "Bearer " + TestToken }));
        }

        [Test]
        public void test_connection_result_never_contains_the_token()
        {
            var result = _subject.Test();

            Assert.That(result.Message, Does.Not.Contain(TestToken));
        }

        [Test]
        public void unauthorized_response_reports_the_http_status()
        {
            _status = HttpStatusCode.Unauthorized;

            var result = _subject.Test();

            Assert.That(result.Ok, Is.False);
            Assert.That(result.StatusCode, Is.EqualTo(401));
            Assert.That(result.Message, Does.Contain("401"));
            Assert.That(result.Message, Does.Not.Contain(TestToken));
        }

        [Test]
        public void daily_budget_exhaustion_reads_as_a_rate_limit_message()
        {
            // The limiter refuses outright once the daily ceiling is reached, which is the
            // deterministic stand-in for a live 429.
            _config.Setup(c => c.HardcoverDailyRequestLimit).Returns(1);

            var first = _subject.Test();
            var second = _subject.Test();

            Assert.That(first.Ok, Is.True);
            Assert.That(second.Ok, Is.False);
            Assert.That(second.Message, Does.StartWith("Rate limited"));
            Assert.That(second.Message, Does.Contain("daily request budget"));
            Assert.That(_requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void upstream_rate_limit_after_retries_reads_as_a_rate_limit_message()
        {
            _status = (HttpStatusCode)429;

            var task = Task.Run(() => _subject.Test());

            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted && deadline.ElapsedMilliseconds < 5000)
            {
                _clock.Advance(TimeSpan.FromSeconds(1));
                task.Wait(5);
            }

            Assert.That(task.IsCompleted, Is.True, "the request must finish within the pump deadline");
            Assert.That(task.Result.Ok, Is.False);
            Assert.That(task.Result.Message, Does.StartWith("Rate limited"));
            Assert.That(task.Result.StatusCode, Is.EqualTo(429));
        }

        [Test]
        public void missing_token_reports_a_failure_without_an_http_call()
        {
            _config.Setup(c => c.HardcoverApiToken).Returns(string.Empty);

            var result = _subject.Test();

            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Does.Contain("HardcoverApiToken"));
            Assert.That(_requests, Is.Empty);
        }
    }
}
