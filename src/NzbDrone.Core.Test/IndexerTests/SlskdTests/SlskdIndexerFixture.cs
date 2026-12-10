using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Moq;
using Newtonsoft.Json;
using NLog;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Slskd;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Soulseek;

namespace NzbDrone.Core.Test.IndexerTests.SlskdTests
{
    [TestFixture]
    public class SlskdIndexerFixture
    {
        private Mock<ISlskdProxy> _proxy;
        private Mock<IIndexerStatusService> _status;
        private SlskdIndexerSettings _settings;
        private TestIndexer _subject;

        private sealed class TestIndexer : SlskdIndexer
        {
            public TestIndexer(ISlskdProxy proxy, IIndexerStatusService status)
                : base(proxy, status, Mock.Of<IConfigService>(), Mock.Of<IParsingService>(), LogManager.GetLogger("SlskdIndexerFixture"))
            {
            }

            protected override TimeSpan SearchBudget => TimeSpan.FromMilliseconds(150);
            protected override TimeSpan PollInterval => TimeSpan.FromMilliseconds(5);
            protected override TimeSpan CleanupBudget => TimeSpan.FromMilliseconds(30);
        }

        [SetUp]
        public void Setup()
        {
            _proxy = new Mock<ISlskdProxy>();
            _status = new Mock<IIndexerStatusService>();
            _settings = new SlskdIndexerSettings { BaseUrl = "http://localhost:5030", ApiKey = "secret" };
            _subject = new TestIndexer(_proxy.Object, _status.Object)
            {
                Definition = new IndexerDefinition { Id = 42, Name = "Test slskd", Priority = 7, Settings = _settings }
            };
            _proxy.Setup(p => p.CreateSearch(_settings, It.IsAny<string>(), It.IsAny<int>()))
                .ReturnsAsync(new SlskdSearch { Id = "search-one", IsComplete = true });
            _proxy.Setup(p => p.GetResponses(_settings, It.IsAny<string>())).ReturnsAsync(new List<SlskdResponse>());
            _proxy.Setup(p => p.StopSearch(_settings, It.IsAny<string>())).Returns(Task.CompletedTask);
            _proxy.Setup(p => p.DeleteSearch(_settings, It.IsAny<string>())).Returns(Task.CompletedTask);
            _proxy.Setup(p => p.TestConnection(_settings)).Returns(Task.CompletedTask);
        }

        private BookSearchCriteria BookSearch(string title = "Requested Book")
        {
            return new BookSearchCriteria { Author = new Author { Name = "Requested Author" }, BookTitle = title, InteractiveSearch = true };
        }

        private SlskdFile File(string name, long size = 100)
        {
            return new SlskdFile { Filename = name, Size = size };
        }

        private void Responses(params SlskdFile[] files)
        {
            _proxy.Setup(p => p.GetResponses(_settings, It.IsAny<string>())).ReturnsAsync(new List<SlskdResponse>
            {
                new SlskdResponse { Username = "peer", Files = files.ToList() }
            });
        }

        private void VerifyCleanup()
        {
            _proxy.Verify(p => p.StopSearch(_settings, "search-one"), Times.Once());
            _proxy.Verify(p => p.DeleteSearch(_settings, "search-one"), Times.Once());
        }

        [Test]
        public async Task should_query_with_spaces_and_preserve_actual_title_and_cleanup_metadata()
        {
            Responses(File("Books\\Other Author - Other Title.epub"));
            var release = (await _subject.Fetch(BookSearch())).Single();
            _proxy.Verify(p => p.CreateSearch(_settings, "Requested Author Requested Book", It.IsAny<int>()), Times.Once());
            Assert.That(release.Title, Is.EqualTo("Other Author - Other Title [EPUB]"));
            Assert.That(release.Title, Does.Not.Contain("Requested"));
            Assert.That(release.Author, Is.Null);
            Assert.That(release.Book, Is.Null);
            Assert.That(release.IndexerId, Is.EqualTo(42));
            Assert.That(release.Indexer, Is.EqualTo("Test slskd"));
            Assert.That(release.IndexerPriority, Is.EqualTo(7));
            Assert.That(release.DownloadProtocol, Is.EqualTo(DownloadProtocol.Soulseek));
            Assert.That(release.DownloadUrl, Does.Not.Contain("secret"));
            VerifyCleanup();
            _status.Verify(s => s.RecordSuccess(42), Times.Once());
        }

        [Test]
        public async Task should_support_author_search()
        {
            await _subject.Fetch(new AuthorSearchCriteria { Author = new Author { Name = "Actual Author" }, InteractiveSearch = true });
            _proxy.Verify(p => p.CreateSearch(_settings, "Actual Author", It.IsAny<int>()), Times.Once());
        }

        [Test]
        public async Task should_deduplicate_release_ids_across_search_ids_and_queries()
        {
            Responses(File("Books\\Actual Book.epub"), File("Books\\Actual Book.epub"));
            var first = await _subject.Fetch(BookSearch("First Query"));
            _proxy.Setup(p => p.CreateSearch(_settings, It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(new SlskdSearch { Id = "search-two", IsComplete = true });
            var second = await _subject.Fetch(BookSearch("Second Query"));
            Assert.That(first.Count, Is.EqualTo(1));
            Assert.That(second.Single().Guid, Is.EqualTo(first.Single().Guid));
        }

        [TestCase(SlskdMediaType.Both, 2, 1)]
        [TestCase(SlskdMediaType.Ebook, 1, 0)]
        [TestCase(SlskdMediaType.Audiobook, 1, 1)]
        public async Task should_filter_media_type_and_browse_audio_only(SlskdMediaType media, int expected, int browses)
        {
            _settings.MediaType = media;
            var hit = File("Books\\Actual Audio Book\\01.mp3");
            Responses(File("Books\\Actual Ebook.epub"), hit, File("Books\\virus.exe"));
            _proxy.Setup(p => p.BrowseDirectory(_settings, "peer", "Books\\Actual Audio Book")).ReturnsAsync(new List<SlskdFile> { hit, File("Books\\Actual Audio Book\\02.mp3") });
            var releases = await _subject.Fetch(BookSearch());
            Assert.That(releases.Count, Is.EqualTo(expected));
            _proxy.Verify(p => p.BrowseDirectory(_settings, "peer", "Books\\Actual Audio Book"), Times.Exactly(browses));
            if (media != SlskdMediaType.Ebook)
            {
                Assert.That(releases.Single(r => r.Container == "mp3").Soulseek.Files.Count, Is.EqualTo(2));
            }
        }

        [Test]
        public async Task should_skip_malformed_and_root_audio_paths_without_browsing()
        {
            Responses(File(@"Books\..\01.mp3"), File("01.mp3"), File(@"Books\..\Book.epub"));
            Assert.That(await _subject.Fetch(BookSearch()), Is.Empty);
            _proxy.Verify(p => p.BrowseDirectory(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never());
        }

        [Test]
        public async Task should_browse_one_folder_once_for_multiple_hits()
        {
            var first = File("Books\\Actual Book\\01.mp3");
            var second = File("Books\\Actual Book\\02.mp3");
            Responses(first, second, first);
            _proxy.Setup(p => p.BrowseDirectory(_settings, "peer", "Books\\Actual Book")).ReturnsAsync(new List<SlskdFile> { first, second });
            Assert.That((await _subject.Fetch(BookSearch())).Single().Soulseek.Files.Count, Is.EqualTo(2));
            _proxy.Verify(p => p.BrowseDirectory(_settings, "peer", "Books\\Actual Book"), Times.Once());
        }

        [Test]
        public async Task should_not_block_successful_ebooks_when_an_unrelated_peer_browse_fails()
        {
            Responses(File(@"Books\Actual Ebook.epub"), File(@"Books\Unavailable Audio Book\01.mp3"));
            _proxy.Setup(p => p.BrowseDirectory(_settings, "peer", @"Books\Unavailable Audio Book"))
                .ThrowsAsync(new HttpRequestException("peer unavailable"));

            Assert.That(await _subject.Fetch(BookSearch()), Has.Count.EqualTo(1));
            _status.Verify(s => s.RecordSuccess(42), Times.Once());
            _status.Verify(s => s.RecordFailure(42, It.IsAny<TimeSpan>()), Times.Never());
            VerifyCleanup();
        }

        [Test]
        public async Task should_not_block_verified_audiobook_when_another_directory_fails()
        {
            _settings.MediaType = SlskdMediaType.Audiobook;
            var first = File(@"Books\Complete Audio Book\01.mp3");
            var second = File(@"Books\Complete Audio Book\02.mp3");
            Responses(first, File(@"Books\Unavailable Audio Book\01.mp3"));
            _proxy.Setup(p => p.BrowseDirectory(_settings, "peer", @"Books\Complete Audio Book"))
                .ReturnsAsync(new List<SlskdFile> { first, second });
            _proxy.Setup(p => p.BrowseDirectory(_settings, "peer", @"Books\Unavailable Audio Book"))
                .ThrowsAsync(new HttpRequestException("peer unavailable"));

            var releases = await _subject.Fetch(BookSearch());
            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases.Single().Soulseek.Files.Count, Is.EqualTo(2));
            _status.Verify(s => s.RecordSuccess(42), Times.Once());
            _status.Verify(s => s.RecordFailure(42, It.IsAny<TimeSpan>()), Times.Never());
            VerifyCleanup();
        }

        [Test]
        public async Task should_never_promote_a_chapter_when_directory_browse_fails()
        {
            Responses(File("Books\\Actual Audio Book\\01.mp3"));
            _proxy.Setup(p => p.BrowseDirectory(_settings, "peer", "Books\\Actual Audio Book")).ThrowsAsync(new HttpRequestException("unavailable"));
            Assert.That(await _subject.Fetch(BookSearch()), Is.Empty);
            _status.Verify(s => s.RecordFailure(42, It.IsAny<TimeSpan>()), Times.Once());
            VerifyCleanup();
        }

        [Test]
        public async Task should_not_consume_locked_file_collection()
        {
            // slskd returns public Files and LockedFiles separately. The shared response contract
            // deliberately exposes only Files, so locked-only peers cannot produce releases.
            var response = JsonConvert.DeserializeObject<SlskdResponse>("{\"username\":\"peer\",\"files\":[],\"lockedFiles\":[{\"filename\":\"Books\\\\Locked Book.epub\",\"size\":123,\"isLocked\":true}]}");
            _proxy.Setup(p => p.GetResponses(_settings, "search-one")).ReturnsAsync(new List<SlskdResponse> { response });
            Assert.That(await _subject.Fetch(BookSearch()), Is.Empty);
            _proxy.Verify(p => p.BrowseDirectory(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never());
        }

        [Test]
        public async Task should_poll_until_complete_and_always_stop_and_delete()
        {
            _proxy.Setup(p => p.CreateSearch(_settings, It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(new SlskdSearch { Id = "search-one", IsComplete = false });
            _proxy.SetupSequence(p => p.GetSearch(_settings, "search-one"))
                .ReturnsAsync(new SlskdSearch { Id = "search-one", IsComplete = false })
                .ReturnsAsync(new SlskdSearch { Id = "search-one", IsComplete = true });
            Responses(File("Actual Book.epub"));
            Assert.That(await _subject.Fetch(BookSearch()), Has.Count.EqualTo(1));
            _proxy.Verify(p => p.GetSearch(_settings, "search-one"), Times.Exactly(2));
            VerifyCleanup();
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task should_flush_buffered_responses_before_final_snapshot_and_delete(bool complete)
        {
            var stopped = false;
            var snapshotRead = false;
            var readsAfterStop = 0;
            var deletedAfterSnapshot = false;
            _settings.MediaType = SlskdMediaType.Ebook;
            _proxy.Setup(p => p.CreateSearch(_settings, It.IsAny<string>(), It.IsAny<int>()))
                .ReturnsAsync(new SlskdSearch { Id = "search-one", IsComplete = complete, ResponseCount = 1 });
            _proxy.Setup(p => p.GetSearch(_settings, "search-one"))
                .ReturnsAsync(() => new SlskdSearch { Id = "search-one", IsComplete = complete || stopped, ResponseCount = 1 });
            _proxy.Setup(p => p.GetResponses(_settings, "search-one")).ReturnsAsync(() =>
            {
                var ready = stopped && ++readsAfterStop >= 3;
                snapshotRead |= ready;
                return ready
                    ? new List<SlskdResponse> { new SlskdResponse { Username = "peer", Files = new List<SlskdFile> { File("Books\\The Stranger - Albert Camus.epub") } } }
                    : new List<SlskdResponse>();
            });
            _proxy.Setup(p => p.StopSearch(_settings, "search-one"))
                .Callback(() => stopped = true).Returns(Task.CompletedTask);
            _proxy.Setup(p => p.DeleteSearch(_settings, "search-one"))
                .Callback(() => deletedAfterSnapshot = snapshotRead).Returns(Task.CompletedTask);

            var releases = await _subject.Fetch(BookSearch("The Stranger"));

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(deletedAfterSnapshot, Is.True, "Read buffered responses before deleting the remote search");
            VerifyCleanup();
            _status.Verify(s => s.RecordSuccess(42), Times.Once());
        }

        [Test]
        [Timeout(5000)]
        public async Task should_bound_search_even_when_remote_never_completes()
        {
            _proxy.Setup(p => p.CreateSearch(_settings, It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(new SlskdSearch { Id = "search-one", IsComplete = false });
            _proxy.Setup(p => p.GetSearch(_settings, "search-one")).ReturnsAsync(new SlskdSearch { Id = "search-one", IsComplete = false });
            Responses(File("Actual Book.epub"));
            var timer = Stopwatch.StartNew();
            Assert.That(await _subject.Fetch(BookSearch()), Has.Count.EqualTo(1));
            Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
            VerifyCleanup();
        }

        [Test]
        [Timeout(5000)]
        public async Task should_bound_hung_proxy_call_and_still_clean_up()
        {
            _proxy.Setup(p => p.GetResponses(_settings, "search-one")).Returns(new TaskCompletionSource<List<SlskdResponse>>().Task);
            var timer = Stopwatch.StartNew();
            Assert.That(await _subject.Fetch(BookSearch()), Is.Empty);
            Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
            VerifyCleanup();
            _status.Verify(s => s.RecordFailure(42, It.IsAny<TimeSpan>()), Times.Once());
        }

        [Test]
        [Timeout(5000)]
        public async Task should_bound_hung_directory_browse_and_never_return_chapter_hit()
        {
            Responses(File("Books\\Actual Book\\01.mp3"));
            _proxy.Setup(p => p.BrowseDirectory(_settings, "peer", "Books\\Actual Book")).Returns(new TaskCompletionSource<List<SlskdFile>>().Task);
            Assert.That(await _subject.Fetch(BookSearch()), Is.Empty);
            VerifyCleanup();
        }

        [Test]
        [Timeout(5000)]
        public async Task should_clean_up_late_search_creation_after_local_timeout()
        {
            var create = new TaskCompletionSource<SlskdSearch>();
            var deleted = new TaskCompletionSource<bool>();
            _proxy.Setup(p => p.CreateSearch(_settings, It.IsAny<string>(), It.IsAny<int>())).Returns(create.Task);
            _proxy.Setup(p => p.DeleteSearch(_settings, "search-one")).Callback(() => deleted.TrySetResult(true)).Returns(Task.CompletedTask);
            Assert.That(await _subject.Fetch(BookSearch()), Is.Empty);
            create.SetResult(new SlskdSearch { Id = "search-one" });
            await deleted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            VerifyCleanup();
        }

        [Test]
        public async Task should_attempt_delete_if_stop_fails_without_losing_results()
        {
            Responses(File("Actual Book.epub"));
            _proxy.Setup(p => p.StopSearch(_settings, "search-one")).ThrowsAsync(new InvalidOperationException("stop failed"));
            _proxy.Setup(p => p.DeleteSearch(_settings, "search-one")).ThrowsAsync(new InvalidOperationException("delete failed"));
            Assert.That(await _subject.Fetch(BookSearch()), Has.Count.EqualTo(1));
            VerifyCleanup();
            _status.Verify(s => s.RecordSuccess(42), Times.Once());
            _status.Verify(s => s.RecordFailure(42, It.IsAny<TimeSpan>()), Times.Never());
        }

        [Test]
        [Timeout(5000)]
        public async Task should_bound_cleanup_calls_independently()
        {
            Responses(File("Actual Book.epub"));
            _proxy.Setup(p => p.StopSearch(_settings, "search-one")).Returns(new TaskCompletionSource<bool>().Task);
            _proxy.Setup(p => p.DeleteSearch(_settings, "search-one")).Returns(new TaskCompletionSource<bool>().Task);
            var timer = Stopwatch.StartNew();
            Assert.That(await _subject.Fetch(BookSearch()), Has.Count.EqualTo(1));
            Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
            VerifyCleanup();
        }

        [Test]
        public async Task should_cleanup_and_record_failure_when_response_fetch_fails()
        {
            _proxy.Setup(p => p.GetResponses(_settings, "search-one")).ThrowsAsync(new InvalidOperationException("bad response"));
            Assert.That(await _subject.Fetch(BookSearch()), Is.Empty);
            _status.Verify(s => s.RecordFailure(42, It.IsAny<TimeSpan>()), Times.Once());
            VerifyCleanup();
        }

        [Test]
        public async Task should_record_connection_failure_separately()
        {
            _proxy.Setup(p => p.CreateSearch(_settings, It.IsAny<string>(), It.IsAny<int>())).ThrowsAsync(new WebException("connection", WebExceptionStatus.ConnectFailure));
            Assert.That(await _subject.Fetch(BookSearch()), Is.Empty);
            _status.Verify(s => s.RecordConnectionFailure(42), Times.Once());
            _proxy.Verify(p => p.DeleteSearch(_settings, It.IsAny<string>()), Times.Never());
        }

        [Test]
        public async Task should_limit_results_after_deduplication()
        {
            _settings.ResultLimit = 2;
            Responses(File("Actual Book.epub"), File("Actual Book.epub"), File("Other Book.epub"), File("Third Book.epub"));
            Assert.That(await _subject.Fetch(BookSearch()), Has.Count.EqualTo(2));
        }

        [Test]
        public async Task should_not_offer_rss_or_automatic_search_by_default()
        {
            Assert.That(_subject.SupportsRss, Is.False);
            Assert.That(_subject.SupportsSearch, Is.True);
            Assert.That(await _subject.FetchRecent(), Is.Empty);
            var definition = (IndexerDefinition)_subject.DefaultDefinitions.Single();
            Assert.That(definition.EnableRss, Is.False);
            Assert.That(definition.EnableAutomaticSearch, Is.False);
            Assert.That(definition.EnableInteractiveSearch, Is.True);
            _proxy.VerifyNoOtherCalls();
        }

        [Test]
        public void should_test_session_without_creating_search_or_requiring_results()
        {
            Assert.That(_subject.Test().IsValid, Is.True);
            _proxy.Verify(p => p.TestConnection(_settings), Times.Once());
            _proxy.Verify(p => p.CreateSearch(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never());
            _status.Verify(s => s.RecordSuccess(42), Times.Once());
        }

        [Test]
        public void should_report_connection_test_failure_without_leaking_credentials()
        {
            _proxy.Setup(p => p.TestConnection(_settings)).ThrowsAsync(new InvalidOperationException("secret"));
            var result = _subject.Test();
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Errors.Single().ErrorMessage, Does.Not.Contain("secret"));
            _status.Verify(s => s.RecordFailure(42, It.IsAny<TimeSpan>()), Times.Once());
        }

        [Test]
        public void should_not_construct_http_download_request_for_soulseek_link()
        {
            Assert.Throws<NotSupportedException>(() => _subject.GetDownloadRequest("slskd://release/abc"));
        }
    }
}
