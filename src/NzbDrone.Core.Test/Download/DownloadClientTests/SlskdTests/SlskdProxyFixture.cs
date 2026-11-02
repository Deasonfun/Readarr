using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download.Clients.Slskd;
using NzbDrone.Core.Soulseek;

namespace NzbDrone.Core.Test.Download.DownloadClientTests.SlskdTests
{
    [TestFixture]
    public class SlskdProxyFixture
    {
        private Mock<IHttpClient> _http;
        private SlskdProxy _subject;
        private SlskdSettings _settings;
        private List<HttpRequest> _requests;
        private string _response;
        private HttpStatusCode _status;

        [SetUp]
        public void Setup()
        {
            _settings = new SlskdSettings { BaseUrl = "http://localhost:5030/slskd/", ApiKey = "private-key" };
            _requests = new List<HttpRequest>();
            _response = "{}";
            _status = HttpStatusCode.OK;
            _http = new Mock<IHttpClient>();
            _http.Setup(h => h.ExecuteAsync(It.IsAny<HttpRequest>())).Returns<HttpRequest>(r =>
            {
                _requests.Add(r);
                return Task.FromResult(new HttpResponse(r, new HttpHeader(), _response, _status));
            });
            _subject = new SlskdProxy(_http.Object);
        }

        [Test]
        public async Task connection_accepts_empty_200_and_preserves_url_base()
        {
            _response = string.Empty;
            await _subject.TestConnection(_settings);
            var request = _requests.Single();
            Assert.That(request.Url.FullUri, Is.EqualTo("http://localhost:5030/slskd/api/v0/session"));
            Assert.That(request.Headers.GetValues("X-API-Key"), Is.EqualTo(new[] { "private-key" }));
            Assert.That(request.RequestTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(request.AllowAutoRedirect, Is.False);
            Assert.That(request.LogResponseContent, Is.False);
            Assert.That(request.ContentSummary, Does.Not.Contain("private-key"));
        }

        [Test]
        public async Task search_contract_includes_minimum_timeout_and_array_responses()
        {
            _response = "{\"id\":\"search-id\",\"isComplete\":false}";
            Assert.That((await _subject.CreateSearch(_settings, "an author", 1)).Id, Is.EqualTo("search-id"));
            using (var body = JsonDocument.Parse(_requests.Last().ContentData))
            {
                Assert.That(body.RootElement.GetProperty("searchText").GetString(), Is.EqualTo("an author"));
                Assert.That(body.RootElement.GetProperty("searchTimeout").GetInt32(), Is.EqualTo(5000));
            }

            _response = "[{\"username\":\"peer\",\"files\":[{\"filename\":\"books\\\\a.epub\",\"size\":42}],\"hasFreeUploadSlot\":true,\"queueLength\":2,\"uploadSpeed\":300}]";
            var response = (await _subject.GetResponses(_settings, "search-id")).Single();
            Assert.That(response.Files.Single().Size, Is.EqualTo(42));
            Assert.That(response.HasFreeUploadSlot, Is.True);
            await _subject.StopSearch(_settings, "search-id");
            Assert.That(_requests.Last().Method, Is.EqualTo(HttpMethod.Put));
            await _subject.DeleteSearch(_settings, "search-id");
            Assert.That(_requests.Last().Method, Is.EqualTo(HttpMethod.Delete));
        }

        [TestCase(1, 5000)]
        [TestCase(15, 15000)]
        [TestCase(30, 30000)]
        [TestCase(120, 120000)]
        [TestCase(int.MaxValue, 120000)]
        public async Task converts_search_seconds_to_bounded_wire_milliseconds(int seconds, int milliseconds)
        {
            _response = "{\"id\":\"search-id\",\"isComplete\":false}";

            await _subject.CreateSearch(_settings, "Albert Camus The Stranger", seconds);

            using var body = JsonDocument.Parse(_requests.Single().ContentData);
            Assert.That(body.RootElement.GetProperty("searchTimeout").GetInt32(), Is.EqualTo(milliseconds));
        }

        [Test]
        public async Task directory_endpoint_posts_request_and_expands_only_requested_directory()
        {
            _response = "[{\"name\":\"books\\\\author\",\"files\":[{\"filename\":\"a.epub\",\"size\":42}]},{\"name\":\"other\",\"files\":[{\"filename\":\"b.epub\",\"size\":43}]}]";
            var files = await _subject.BrowseDirectory(_settings, "peer name", "books\\author");
            Assert.That(files.Single().Filename, Is.EqualTo("books\\author\\a.epub"));
            Assert.That(_requests.Single().Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(_requests.Single().Url.FullUri, Does.EndWith("/users/peer%20name/directory"));
            using var body = JsonDocument.Parse(_requests.Single().ContentData);
            Assert.That(body.RootElement.GetProperty("directory").GetString(), Is.EqualTo("books\\author"));
        }

        [TestCase(201)]
        [TestCase(207)]
        [TestCase(200)]
        public async Task batch_contract_preserves_partial_failures(int status)
        {
            _status = (HttpStatusCode)status;
            _response = "{\"batch\":{\"id\":\"job\",\"username\":\"peer\",\"options\":{\"destination\":\"readarr/job\"},\"transfers\":[]},\"failures\":[{\"filename\":\"book.epub\",\"message\":\"already queued\"}]}";
            var result = await _subject.EnqueueBatch(_settings, "job", "peer", new List<SlskdFile> { new SlskdFile { Filename = "book.epub", Size = 42 } }, "readarr/job");
            Assert.That(result.Failures.Count, Is.EqualTo(1));
            Assert.That(_requests.Single().Url.FullUri, Does.EndWith("/transfers/downloads/batches"));
            using var body = JsonDocument.Parse(_requests.Single().ContentData);
            Assert.That(body.RootElement.GetProperty("id").GetString(), Is.EqualTo("job"));
            Assert.That(body.RootElement.GetProperty("options").GetProperty("destination").GetString(), Is.EqualTo("readarr/job"));
            Assert.That(body.RootElement.GetProperty("files")[0].GetProperty("size").GetInt64(), Is.EqualTo(42));
        }

        [Test]
        public async Task missing_batch_is_null_and_scoped_removal_never_requests_data_deletion()
        {
            _status = HttpStatusCode.NotFound;
            Assert.That(await _subject.GetBatch(_settings, "job"), Is.Null);
            await _subject.RemoveTransfer(_settings, "peer name", "transfer");
            Assert.That(_requests.Last().Method, Is.EqualTo(HttpMethod.Delete));
            Assert.That(_requests.Last().Url.FullUri, Does.EndWith("/transfers/downloads/peer%20name/transfer?remove=true"));
            Assert.That(_requests.Last().ContentData, Is.Null);
        }

        [Test]
        public async Task download_configuration_reads_layout_and_root_without_exposing_other_options()
        {
            _response = "{\"directories\":{\"downloads\":\"/app/downloads\"},\"transfers\":{\"download\":{\"destination\":{\"subdirectory\":\"${SOURCE_DIRECTORY}\"}}}}";
            var configuration = await _subject.GetDownloadConfiguration(_settings);
            Assert.That(configuration.DownloadsRoot, Is.EqualTo("/app/downloads"));
            Assert.That(configuration.Subdirectory, Is.EqualTo("${SOURCE_DIRECTORY}"));
            Assert.That(_requests.Single().Url.FullUri, Does.EndWith("/api/v0/options"));
        }

        [TestCase(400, true)]
        [TestCase(401, true)]
        [TestCase(403, true)]
        [TestCase(404, true)]
        [TestCase(429, true)]
        [TestCase(409, false)]
        [TestCase(500, false)]
        public void preserves_sanitized_http_status_for_definitive_enqueue_rejections(int status, bool definitive)
        {
            _status = (HttpStatusCode)status;
            _response = "private-key";
            var error = Assert.ThrowsAsync<SlskdHttpException>(() => _subject.EnqueueBatch(_settings, "job", "peer", new List<SlskdFile>(), "readarr/job"));
            Assert.That(error.StatusCode, Is.EqualTo(status));
            Assert.That(error.IsDefinitiveEnqueueRejection, Is.EqualTo(definitive));
            Assert.That(error.ToString(), Does.Not.Contain("private-key"));
        }

        [Test]
        public void rejects_redirect_and_does_not_expose_response_secrets()
        {
            _status = HttpStatusCode.Redirect;
            _response = "private-key";
            var error = Assert.ThrowsAsync<SlskdHttpException>(async () => await _subject.TestConnection(_settings));
            Assert.That(error.Message, Does.Not.Contain("private-key"));
        }

        [TestCase("http://user:password@localhost")]
        [TestCase("http://localhost/?key=secret")]
        [TestCase("file:///etc/passwd")]
        public void rejects_unsafe_base_urls(string url)
        {
            Assert.Throws<ArgumentException>(() => SlskdProxy.NormalizeBaseUrl(url));
        }

        [TestCase("Completed, Succeeded", true, false)]
        [TestCase("Succeeded", false, false)]
        [TestCase("Completed", false, false)]
        [TestCase("Completed, Errored", false, true)]
        [TestCase("Completed, Succeeded, Cancelled", false, true)]
        [TestCase("TimedOut", false, true)]
        [TestCase("Rejected", false, true)]
        [TestCase("Aborted", false, true)]
        [TestCase("InProgress", false, false)]
        public void parses_transfer_state_flags(string state, bool success, bool failure)
        {
            var transfer = new SlskdTransfer { State = state };
            Assert.That(transfer.IsSuccess, Is.EqualTo(success));
            Assert.That(transfer.IsFailure, Is.EqualTo(failure));
        }
    }
}
