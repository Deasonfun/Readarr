using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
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
    public class HardcoverClientFixture
    {
        private const string Query = "query GetBook($id: Int!) { book(id: $id) { id title } }";
        private const string TestToken = "test-hardcover-token";
        private const string ApiKeyEnvironmentVariable = "READARR_HARDCOVER_API_KEY";

        private Mock<IHttpClient> _http;
        private Mock<IConfigService> _config;
        private FakeHardcoverClock _clock;
        private List<HttpRequest> _requests;
        private List<DateTime> _requestTimesUtc;
        private string _response;
        private HttpStatusCode _status;
        private Queue<HttpStatusCode> _statusOverrides;
        private string _retryAfter;
        private string _rateLimitHeader;
        private string _xRateLimitReset;
        private HardcoverClient _subject;
        private string _previousApiKey;

        [SetUp]
        public void Setup()
        {
            _previousApiKey = Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable);
            Environment.SetEnvironmentVariable(ApiKeyEnvironmentVariable, null);

            _requests = new List<HttpRequest>();
            _requestTimesUtc = new List<DateTime>();
            _response = "{\"data\":{}}";
            _status = HttpStatusCode.OK;
            _statusOverrides = null;
            _retryAfter = null;
            _rateLimitHeader = null;
            _xRateLimitReset = null;

            _config = new Mock<IConfigService>();
            _config.Setup(c => c.HardcoverApiToken).Returns(TestToken);
            _config.Setup(c => c.HardcoverRequestsPerMinute).Returns(50);
            _config.Setup(c => c.HardcoverDailyRequestLimit).Returns(5000);

            _clock = new FakeHardcoverClock(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var rateLimiter = new HardcoverRateLimiter(_config.Object, _clock, LogManager.GetLogger(nameof(HardcoverClientFixture)));

            _http = new Mock<IHttpClient>();
            _http.Setup(h => h.ExecuteAsync(It.IsAny<HttpRequest>())).Returns<HttpRequest>(r =>
            {
                _requests.Add(r);
                _requestTimesUtc.Add(_clock.UtcNow);

                var status = _status;
                if (_statusOverrides != null && _statusOverrides.Count > 0)
                {
                    status = _statusOverrides.Dequeue();
                }

                var headers = new HttpHeader();
                if (_retryAfter != null)
                {
                    headers["Retry-After"] = _retryAfter;
                }

                if (_rateLimitHeader != null)
                {
                    headers["RateLimit"] = _rateLimitHeader;
                }

                if (_xRateLimitReset != null)
                {
                    headers["X-RateLimit-Reset"] = _xRateLimitReset;
                }

                return Task.FromResult(new HttpResponse(r, headers, _response, status));
            });

            _subject = new HardcoverClient(_config.Object, _http.Object, rateLimiter, LogManager.GetLogger(nameof(HardcoverClientFixture)));
        }

        private void AdvanceClockUntilCompleted(Task task)
        {
            // The limiter never sleeps; it blocks on bounded Monitor.Wait slices. The pump
            // advances fake time in one-second steps so every requested cooldown (including the
            // 60 s headerless-429 floor) is observable, and yields briefly between steps so a
            // background task can observe the pulse and make progress.
            var deadline = Stopwatch.StartNew();
            while (!task.IsCompleted && deadline.ElapsedMilliseconds < 5000)
            {
                _clock.Advance(TimeSpan.FromSeconds(1));

                try
                {
                    task.Wait(5);
                }
                catch (AggregateException)
                {
                    // The task faulted; the loop condition sees IsCompleted and the caller
                    // asserts against task.Exception.
                }
            }
        }

        [TearDown]
        public void TearDown()
        {
            Environment.SetEnvironmentVariable(ApiKeyEnvironmentVariable, _previousApiKey);
        }

        [Test]
        public async Task execute_async_posts_query_to_hardcover_endpoint_with_bearer_authorization()
        {
            _response = "{\"data\":{\"id\":42}}";

            var result = await _subject.ExecuteAsync<GraphQlData>(Query, new { id = 42 });

            Assert.That(result.Id, Is.EqualTo(42));

            var request = _requests.Single();
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.Url.FullUri, Is.EqualTo("https://api.hardcover.app/v1/graphql"));
            Assert.That(request.Headers.GetValues("Authorization"), Is.EqualTo(new[] { "Bearer " + TestToken }));
            Assert.That(request.RequestTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));

            using var body = JsonDocument.Parse(request.ContentData);
            Assert.That(body.RootElement.GetProperty("query").GetString(), Is.EqualTo(Query));
            Assert.That(body.RootElement.GetProperty("variables").GetProperty("id").GetInt32(), Is.EqualTo(42));
        }

        [Test]
        public void graphql_errors_throw_hardcover_exception_with_joined_messages()
        {
            _response = "{\"errors\":[{\"message\":\"Book not found\"},{\"message\":\"Upstream unavailable\"}]}";

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.StartWith("Hardcover returned errors:"));
            Assert.That(exception.Message, Does.Contain("Book not found"));
            Assert.That(exception.Message, Does.Contain("Upstream unavailable"));
        }

        [Test]
        public void graphql_errors_with_data_present_still_throw()
        {
            _response = "{\"data\":{\"id\":42},\"errors\":[{\"message\":\"Partial failure\"}]}";

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.StartWith("Hardcover returned errors:"));
            Assert.That(exception.Message, Does.Contain("Partial failure"));
        }

        [Test]
        public void rate_limited_response_retries_three_times_then_throws()
        {
            _status = (HttpStatusCode)429;

            var task = Task.Run(() => _subject.ExecuteAsync<GraphQlData>(Query, null));
            AdvanceClockUntilCompleted(task);

            Assert.That(task.IsCompleted, Is.True, "the request must finish within the pump deadline");
            Assert.That(task.IsFaulted, Is.True);

            var exception = task.Exception?.GetBaseException() as HardcoverException;
            Assert.That(exception, Is.Not.Null);
            Assert.That(exception.StatusCode, Is.EqualTo(429));
            Assert.That(exception.Message, Does.Contain("retry horizon"));
            Assert.That(_requests, Has.Count.EqualTo(3));
        }

        [Test]
        public void rate_limited_with_retry_after_waits_out_the_window_before_retrying()
        {
            _statusOverrides = new Queue<HttpStatusCode>(new[] { (HttpStatusCode)429, HttpStatusCode.OK });
            _retryAfter = "12";

            var task = Task.Run(() => _subject.ExecuteAsync<GraphQlData>(Query, null));
            AdvanceClockUntilCompleted(task);

            Assert.That(task.IsCompletedSuccessfully, Is.True, "the retry must succeed once the cooldown expires");
            Assert.That(_requests, Has.Count.EqualTo(2));

            var wait = _requestTimesUtc[1] - _requestTimesUtc[0];
            Assert.That(wait, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(12)), "the retry must wait at least the Retry-After window");
        }

        [Test]
        public void rate_limited_with_rate_limit_header_cooldowns_before_retrying()
        {
            _statusOverrides = new Queue<HttpStatusCode>(new[] { (HttpStatusCode)429, HttpStatusCode.OK });
            _rateLimitHeader = "limit=60, remaining=0, reset=5";

            var task = Task.Run(() => _subject.ExecuteAsync<GraphQlData>(Query, null));
            AdvanceClockUntilCompleted(task);

            Assert.That(task.IsCompletedSuccessfully, Is.True);
            Assert.That(_requests, Has.Count.EqualTo(2));

            var wait = _requestTimesUtc[1] - _requestTimesUtc[0];
            Assert.That(wait, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(5)), "the retry must honour the RateLimit reset window");
        }

        [Test]
        public void headerless_rate_limited_response_waits_a_full_upstream_window_before_retrying()
        {
            // No Retry-After/RateLimit hint: the limiter must fall back to one full 60-second
            // upstream window. The previous 1.2 s fallback retried inside the same exhausted
            // window, so the retry was rate limited again and the book failed.
            _statusOverrides = new Queue<HttpStatusCode>(new[] { (HttpStatusCode)429, HttpStatusCode.OK });

            var task = Task.Run(() => _subject.ExecuteAsync<GraphQlData>(Query, null));
            AdvanceClockUntilCompleted(task);

            Assert.That(task.IsCompletedSuccessfully, Is.True, "the 429 must be retried, not thrown at");
            Assert.That(_requests, Has.Count.EqualTo(2));

            var wait = _requestTimesUtc[1] - _requestTimesUtc[0];
            Assert.That(wait, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(60)), "a headerless 429 must wait a full upstream window, not one refill interval");
        }

        [Test]
        public void cancellation_during_hint_parsing_propagates_instead_of_falling_back_to_the_default_cooldown()
        {
            // A cancelled parse is not an unparseable hint: the old catch(Exception) swallowed
            // OperationCanceledException, retried, and hid the cancellation.
            _status = (HttpStatusCode)429;

            var limiter = new Mock<IHardcoverRateLimiter>();
            limiter.SetupGet(l => l.UtcNow).Throws(new OperationCanceledException("cancelled"));
            limiter.Setup(l => l.EnterCooldown(It.IsAny<TimeSpan?>())).Returns(new DateTime(2026, 1, 1, 0, 1, 0, DateTimeKind.Utc));

            var subject = new HardcoverClient(_config.Object, _http.Object, limiter.Object, LogManager.GetLogger(nameof(HardcoverClientFixture)));

            Assert.Throws<OperationCanceledException>(() => subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(_requests, Has.Count.EqualTo(1), "cancellation must surface on the first 429 without a retry");
            limiter.Verify(l => l.EnterCooldown(It.IsAny<TimeSpan?>()), Times.Never());
        }

        [Test]
        public void rate_limited_with_oversized_reset_hints_cools_down_and_retries_instead_of_throwing()
        {
            // Epoch-scale reset hints used to overflow TimeSpan.FromSeconds inside the 429
            // handler: no cooldown was entered, no retry happened, and a System.OverflowException
            // escaped ExecuteAsync. The hints must be discarded and the default cooldown used.
            _statusOverrides = new Queue<HttpStatusCode>(new[] { (HttpStatusCode)429, HttpStatusCode.OK });
            _xRateLimitReset = "1767240000000";
            _rateLimitHeader = "limit=60, remaining=0, reset=999999999999999999";

            var task = Task.Run(() => _subject.ExecuteAsync<GraphQlData>(Query, null));
            AdvanceClockUntilCompleted(task);

            Assert.That(task.IsCompletedSuccessfully, Is.True, "the 429 must be retried, not thrown at");
            Assert.That(_requests, Has.Count.EqualTo(2));

            var wait = _requestTimesUtc[1] - _requestTimesUtc[0];
            Assert.That(wait, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(60)), "a discarded hint must still engage the full default cooldown");
        }

        [Test]
        public void missing_token_throws_without_making_any_http_calls()
        {
            Environment.SetEnvironmentVariable(ApiKeyEnvironmentVariable, null);
            _config.Setup(c => c.HardcoverApiToken).Returns(string.Empty);

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.Contain("HardcoverApiToken"));
            Assert.That(exception.Message, Does.Contain("READARR_HARDCOVER_API_KEY"));
            _http.Verify(h => h.ExecuteAsync(It.IsAny<HttpRequest>()), Times.Never());
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task environment_token_fallback_produces_bearer_request()
        {
            _config.Setup(c => c.HardcoverApiToken).Returns(string.Empty);
            Environment.SetEnvironmentVariable(ApiKeyEnvironmentVariable, "env-fallback-token");

            await _subject.ExecuteAsync<GraphQlData>(Query, null);

            var request = _requests.Single();
            Assert.That(request.Headers.GetValues("Authorization"), Is.EqualTo(new[] { "Bearer env-fallback-token" }));
        }

        [Test]
        public void malformed_success_body_throws_hardcover_exception()
        {
            _response = "<html><body>WAF interstitial</body></html>";

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.Message, Is.EqualTo("Hardcover returned a malformed GraphQL response"));
        }

        [Test]
        public void null_data_in_successful_response_throws_hardcover_exception()
        {
            _response = "{\"data\":null}";

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.Contain("no data"));
            Assert.That(exception.Message, Does.Not.Contain(TestToken));
            Assert.That(exception.Message, Is.EqualTo("Hardcover returned a GraphQL response with no data"));
            Assert.That(exception.StatusCode, Is.Null);
        }

        [Test]
        public void missing_data_in_successful_response_throws_hardcover_exception()
        {
            _response = "{}";

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<HardcoverProxy.HardcoverSearchHydrateData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.Not.Contain(TestToken));
            Assert.That(exception.Message, Is.EqualTo("Hardcover returned a GraphQL response with no data"));
            Assert.That(exception.StatusCode, Is.Null);
        }

        [Test]
        public async Task tolerant_date_deserialization_nulls_malformed_dates_and_retains_valid_dates_and_entities()
        {
            _response = @"{
  ""data"": {
    ""books"": [
      {
        ""id"": 702159,
        ""title"": ""A Game of Thrones"",
        ""release_date"": """",
        ""editions"": [
          {
            ""id"": 32999804,
            ""book_id"": 702159,
            ""title"": ""Le cronache del ghiaccio e del fuoco, Vol. 1"",
            ""release_date"": ""20011-04-19""
          },
          {
            ""id"": 32999805,
            ""book_id"": 702159,
            ""title"": ""A Game of Thrones"",
            ""release_date"": ""2004-12-01T00:00:00Z""
          },
          {
            ""id"": 32999807,
            ""book_id"": 702159,
            ""title"": ""Undated Edition"",
            ""release_date"": null
          }
        ],
        ""contributions"": [
          {
            ""author_id"": 201,
            ""contributable_id"": 702159,
            ""primary_override"": true,
            ""author"": {
              ""id"": 201,
              ""name"": ""Author One"",
              ""born_date"": ""not-a-date"",
              ""death_date"": ""2020-01-15T12:30:00Z""
            }
          }
        ]
      },
      {
        ""id"": 702160,
        ""title"": ""A Clash of Kings"",
        ""release_date"": ""1998-11-16"",
        ""editions"": [
          {
            ""id"": 32999806,
            ""book_id"": 702160,
            ""title"": ""A Clash of Kings Paperback"",
            ""release_date"": ""2004-12-01""
          }
        ],
        ""contributions"": [
          {
            ""author_id"": 202,
            ""contributable_id"": 702160,
            ""primary_override"": true,
            ""author"": {
              ""id"": 202,
              ""name"": ""Author Two"",
              ""born_date"": ""1948-09-20"",
              ""death_date"": ""   ""
            }
          }
        ]
      }
    ]
  }
}";

            var result = await _subject.ExecuteAsync<HardcoverProxy.HardcoverSearchHydrateData>(Query, new { ids = new[] { 702159, 702160 } });

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Books, Has.Count.EqualTo(2));

            var firstBook = result.Books.Single(x => x.Id == 702159);
            Assert.That(firstBook.Title, Is.EqualTo("A Game of Thrones"));
            Assert.That(firstBook.ReleaseDate, Is.Null);
            Assert.That(firstBook.Editions, Has.Count.EqualTo(3));
            Assert.That(firstBook.Editions.Single(x => x.Id == 32999804).ReleaseDate, Is.Null);
            Assert.That(firstBook.Editions.Single(x => x.Id == 32999805).ReleaseDate, Is.EqualTo(new DateTime(2004, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
            Assert.That(firstBook.Editions.Single(x => x.Id == 32999805).ReleaseDate.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(firstBook.Editions.Single(x => x.Id == 32999807).ReleaseDate, Is.Null);
            Assert.That(firstBook.Contributions, Has.Count.EqualTo(1));
            Assert.That(firstBook.Contributions[0].Author.Id, Is.EqualTo(201));
            Assert.That(firstBook.Contributions[0].Author.BornDate, Is.Null);
            Assert.That(firstBook.Contributions[0].Author.DeathDate, Is.EqualTo(new DateTime(2020, 1, 15, 12, 30, 0, DateTimeKind.Utc)));
            Assert.That(firstBook.Contributions[0].Author.DeathDate.Value.Kind, Is.EqualTo(DateTimeKind.Utc));

            var secondBook = result.Books.Single(x => x.Id == 702160);
            Assert.That(secondBook.Title, Is.EqualTo("A Clash of Kings"));
            Assert.That(secondBook.ReleaseDate, Is.EqualTo(new DateTime(1998, 11, 16)));
            Assert.That(secondBook.Editions, Has.Count.EqualTo(1));
            Assert.That(secondBook.Editions[0].ReleaseDate, Is.EqualTo(new DateTime(2004, 12, 1)));
            Assert.That(secondBook.Contributions, Has.Count.EqualTo(1));
            Assert.That(secondBook.Contributions[0].Author.Id, Is.EqualTo(202));
            Assert.That(secondBook.Contributions[0].Author.BornDate, Is.EqualTo(new DateTime(1948, 9, 20)));
            Assert.That(secondBook.Contributions[0].Author.DeathDate, Is.Null);
        }

        [Test]
        public void non_string_release_date_throws_malformed_graphql_response_exception()
        {
            _response = @"{
  ""data"": {
    ""books"": [
      {
        ""id"": 702159,
        ""title"": ""A Game of Thrones"",
        ""release_date"": ""1996-08-06"",
        ""editions"": [
          {
            ""id"": 32999804,
            ""book_id"": 702159,
            ""title"": ""Le cronache del ghiaccio e del fuoco, Vol. 1"",
            ""release_date"": 200110419
          }
        ],
        ""contributions"": []
      }
    ]
  }
}";

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<HardcoverProxy.HardcoverSearchHydrateData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.Message, Is.EqualTo("Hardcover returned a malformed GraphQL response"));
            Assert.That(exception.StatusCode, Is.Null);
        }

        [Test]
        public void unauthorized_response_throws_with_status_code_after_single_request()
        {
            _status = (HttpStatusCode)401;

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.StatusCode, Is.EqualTo(401));
            Assert.That(exception.Message, Does.Not.Contain(TestToken));
            _http.Verify(h => h.ExecuteAsync(It.IsAny<HttpRequest>()), Times.Once());
            Assert.That(_requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void forbidden_response_throws_with_status_code_after_single_request()
        {
            _status = (HttpStatusCode)403;

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.StatusCode, Is.EqualTo(403));
            Assert.That(exception.Message, Does.Not.Contain(TestToken));
            _http.Verify(h => h.ExecuteAsync(It.IsAny<HttpRequest>()), Times.Once());
            Assert.That(_requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task client_requests_queue_behind_the_shared_limiter()
        {
            // Ten requests consume the seeded burst; the eleventh must queue until the fake
            // clock refills a token. If the send path bypassed the limiter this test would
            // hang on the "must block" probe failing instead.
            for (var i = 0; i < 10; i++)
            {
                await _subject.ExecuteAsync<GraphQlData>(Query, null);
            }

            var eleventh = Task.Run(() => _subject.ExecuteAsync<GraphQlData>(Query, null));
            Assert.That(eleventh.Wait(TimeSpan.FromMilliseconds(100)), Is.False, "the request must queue behind the drained bucket");

            _clock.Advance(TimeSpan.FromSeconds(1.2));
            Assert.That(eleventh.Wait(TimeSpan.FromSeconds(1)), Is.True);

            Assert.That(_requests, Has.Count.EqualTo(11));
        }

        [Test]
        public void cancellation_is_observed_while_the_request_is_queued_behind_the_limiter()
        {
            // Drain the seeded burst: the next request must block inside Acquire, never on
            // the wire. If SendAsync did not thread the token through, the cancel below
            // would leave the task parked until a token refills and this test would fail.
            for (var i = 0; i < 10; i++)
            {
                _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult();
            }

            Assert.That(_requests, Has.Count.EqualTo(10));

            using var cancellation = new CancellationTokenSource();
            var queued = Task.Run(() => _subject.ExecuteAsync<GraphQlData>(Query, null, cancellation.Token));

            Assert.That(queued.Wait(TimeSpan.FromMilliseconds(150)), Is.False, "the request must be queued behind the drained bucket");
            Assert.That(_requests, Has.Count.EqualTo(10), "a queued request must not reach the wire");

            cancellation.Cancel();

            // AsyncWaitHandle rather than Task.Wait: Wait throws AggregateException when the
            // task completes as canceled, which is the expected outcome here.
            Assert.That(((IAsyncResult)queued).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(2)), Is.True, "cancellation must be observed within the limiter's bounded wait slices");
            Assert.That(queued.IsCanceled, Is.True, "the queued request must surface cancellation");

            Assert.That(_requests, Has.Count.EqualTo(10), "the cancelled request must never have been sent");
        }

        [Test]
        public void transport_failure_preserves_inner_exception_and_redacts_message()
        {
            var transportFailure = new WebException("connection timed out for " + TestToken, WebExceptionStatus.Timeout);
            _http.Setup(h => h.ExecuteAsync(It.IsAny<HttpRequest>())).ThrowsAsync(transportFailure);

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.InnerException, Is.SameAs(transportFailure));
            Assert.That(exception.Message, Does.Contain(nameof(WebException)));
            Assert.That(exception.Message, Does.Contain(WebExceptionStatus.Timeout.ToString()));
            Assert.That(exception.Message, Does.Not.Contain(TestToken));
            Assert.That(exception.Message, Does.Not.Contain(transportFailure.Message));
        }

        [Test]
        public void http_request_exception_message_ends_at_type_name_without_status_suffix()
        {
            var transportFailure = new HttpRequestException("connection reset for " + TestToken);
            _http.Setup(h => h.ExecuteAsync(It.IsAny<HttpRequest>())).ThrowsAsync(transportFailure);

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.InnerException, Is.SameAs(transportFailure));
            Assert.That(exception.Message, Is.EqualTo("Hardcover request failed; verify connectivity and API token configuration (HttpRequestException)"));
            Assert.That(exception.Message, Does.Not.Contain(TestToken));
            Assert.That(exception.Message, Does.Not.Contain("status"));
        }

        [Test]
        public async Task environment_token_wins_over_a_different_stored_token()
        {
            _config.Setup(c => c.HardcoverApiToken).Returns("ui-token");
            Environment.SetEnvironmentVariable(ApiKeyEnvironmentVariable, "env-wins-token");

            await _subject.ExecuteAsync<GraphQlData>(Query, null);

            var request = _requests.Single();
            Assert.That(request.Headers.GetValues("Authorization"), Is.EqualTo(new[] { "Bearer env-wins-token" }));
        }

        [Test]
        public async Task token_saved_after_construction_is_used_without_rebuilding_the_client()
        {
            // The token is resolved per request, never captured in a field at construction: a
            // client built while nothing was configured picks up the value saved afterwards.
            _config.Setup(c => c.HardcoverApiToken).Returns(string.Empty);

            var limiter = new HardcoverRateLimiter(_config.Object, _clock, LogManager.GetLogger(nameof(HardcoverClientFixture)));
            var client = new HardcoverClient(_config.Object, _http.Object, limiter, LogManager.GetLogger(nameof(HardcoverClientFixture)));

            _config.Setup(c => c.HardcoverApiToken).Returns("rotated-token");

            await client.ExecuteAsync<GraphQlData>(Query, null);

            var request = _requests.Single();
            Assert.That(request.Headers.GetValues("Authorization"), Is.EqualTo(new[] { "Bearer rotated-token" }));
        }

        private class GraphQlData
        {
            public int Id { get; set; }
        }
    }
}
