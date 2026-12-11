using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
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
        private List<HttpRequest> _requests;
        private string _response;
        private HttpStatusCode _status;
        private HardcoverClient _subject;
        private string _previousApiKey;

        [SetUp]
        public void Setup()
        {
            _previousApiKey = Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable);
            Environment.SetEnvironmentVariable(ApiKeyEnvironmentVariable, null);

            _requests = new List<HttpRequest>();
            _response = "{\"data\":{}}";
            _status = HttpStatusCode.OK;

            _config = new Mock<IConfigService>();
            _config.Setup(c => c.HardcoverApiToken).Returns(TestToken);

            _http = new Mock<IHttpClient>();
            _http.Setup(h => h.ExecuteAsync(It.IsAny<HttpRequest>())).Returns<HttpRequest>(r =>
            {
                _requests.Add(r);
                return Task.FromResult(new HttpResponse(r, new HttpHeader(), _response, _status));
            });

            _subject = new HardcoverClient(_config.Object, _http.Object, LogManager.GetLogger(nameof(HardcoverClientFixture)));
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

            Assert.That(exception.Message, Does.Contain("Book not found"));
            Assert.That(exception.Message, Does.Contain("Upstream unavailable"));
        }

        [Test]
        public void graphql_errors_with_data_present_still_throw()
        {
            _response = "{\"data\":{\"id\":42},\"errors\":[{\"message\":\"Partial failure\"}]}";

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.Contain("Partial failure"));
        }

        [Test]
        public async Task rate_limited_response_retries_three_times_then_throws()
        {
            _status = (HttpStatusCode)429;

            HardcoverException exception = null;
            try
            {
                await _subject.ExecuteAsync<GraphQlData>(Query, null);
                Assert.Fail("Expected a HardcoverException");
            }
            catch (HardcoverException ex)
            {
                exception = ex;
            }

            Assert.That(_requests, Has.Count.EqualTo(3));
            Assert.That(exception.StatusCode, Is.EqualTo(429));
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

            Assert.That(exception.Message, Does.Contain("malformed"));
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

        private class GraphQlData
        {
            public int Id { get; set; }
        }
    }
}
