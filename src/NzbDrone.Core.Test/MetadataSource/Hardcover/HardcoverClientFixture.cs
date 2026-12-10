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

        private Mock<IHttpClient> _http;
        private Mock<IConfigService> _config;
        private List<HttpRequest> _requests;
        private string _response;
        private HttpStatusCode _status;
        private HardcoverClient _subject;

        [SetUp]
        public void Setup()
        {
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
            Environment.SetEnvironmentVariable("READARR_HARDCOVER_API_KEY", null);
            _config.Setup(c => c.HardcoverApiToken).Returns(string.Empty);

            var exception = Assert.Throws<HardcoverException>(() => _subject.ExecuteAsync<GraphQlData>(Query, null).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.Contain("HardcoverApiToken"));
            Assert.That(exception.Message, Does.Contain("READARR_HARDCOVER_API_KEY"));
            _http.Verify(h => h.ExecuteAsync(It.IsAny<HttpRequest>()), Times.Never());
            Assert.That(_requests, Is.Empty);
        }

        private class GraphQlData
        {
            public int Id { get; set; }
        }
    }
}
