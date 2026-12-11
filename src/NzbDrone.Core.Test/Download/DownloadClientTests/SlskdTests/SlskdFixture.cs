using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using NLog;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Clients.Slskd;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.RemotePathMappings;
using NzbDrone.Core.Soulseek;
using SlskdClient = NzbDrone.Core.Download.Clients.Slskd.Slskd;

namespace NzbDrone.Core.Test.Download.DownloadClientTests.SlskdTests
{
    [TestFixture]
    public class SlskdFixture
    {
        private string _appData;
        private Mock<IAppFolderInfo> _folders;
        private Mock<ISlskdProxy> _proxy;
        private Mock<IDiskProvider> _disk;
        private Mock<IRemotePathMappingService> _mappings;
        private SlskdSettings _settings;
        private SlskdJobStore _store;
        private SlskdClient _subject;
        private SlskdBatch _batch;

        [SetUp]
        public void Setup()
        {
            _appData = Path.Combine(TestContext.CurrentContext.WorkDirectory, "slskd-test-" + Guid.NewGuid());
            _folders = new Mock<IAppFolderInfo>();
            _folders.SetupGet(f => f.AppDataFolder).Returns(_appData);
            _store = new SlskdJobStore(_folders.Object);
            _proxy = new Mock<ISlskdProxy>();
            _proxy.Setup(p => p.GetDownloadConfiguration(It.IsAny<ISlskdSettings>())).ReturnsAsync(() =>
                new SlskdDownloadConfiguration { DownloadsRoot = _settings.CompletedDownloadRoot, Subdirectory = "${SOURCE_DIRECTORY}" });
            _proxy.Setup(p => p.RemoveTransfer(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>())).Returns(Task.CompletedTask);
            _proxy.Setup(p => p.GetBatch(It.IsAny<ISlskdSettings>(), It.IsAny<string>())).ReturnsAsync(() => _batch);
            _disk = new Mock<IDiskProvider>();
            _disk.Setup(d => d.FolderExists(It.IsAny<string>())).Returns(true);
            _disk.Setup(d => d.FileExists(It.IsAny<string>())).Returns(true);
            _disk.Setup(d => d.GetFileSize(It.IsAny<string>())).Returns(42L);
            _mappings = new Mock<IRemotePathMappingService>();
            _mappings.Setup(m => m.RemapRemoteToLocal(It.IsAny<string>(), It.IsAny<OsPath>())).Returns<string, OsPath>((h, p) => p);
            _settings = new SlskdSettings { BaseUrl = "http://localhost:5030/slskd", ApiKey = "secret-key", CompletedDownloadRoot = "/downloads" };
            _batch = null;
            _subject = NewClient();
            AcceptBatch();
        }

        [TearDown]
        public void Cleanup()
        {
            if (Directory.Exists(_appData))
            {
                Directory.Delete(_appData, true);
            }
        }

        private SlskdClient NewClient()
        {
            return new SlskdClient(_proxy.Object, new SlskdJobStore(_folders.Object), Mock.Of<IConfigService>(), _disk.Object, _mappings.Object, LogManager.GetCurrentClassLogger())
            {
                Definition = new DownloadClientDefinition { Id = 7, Name = "slskd test", Settings = _settings }
            };
        }

        private RemoteBook Book()
        {
            return new RemoteBook
            {
                Release = new ReleaseInfo
                {
                    Title = "Author - Book",
                    Soulseek = new SoulseekRelease
                    {
                        BaseUrl = _settings.BaseUrl,
                        Username = "peer",
                        Files = new List<SlskdFile>
                        {
                            new SlskdFile { Filename = "share\\book\\01.epub", Size = 42 },
                            new SlskdFile { Filename = "share\\book\\02.epub", Size = 42 }
                        }
                    }
                }
            };
        }

        private void AcceptBatch(int take = 2, bool failures = false)
        {
            _proxy.Setup(p => p.EnqueueBatch(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<List<SlskdFile>>(), It.IsAny<string>()))
                .Returns<ISlskdSettings, string, string, List<SlskdFile>, string>((settings, id, username, files, destination) =>
                {
                    var prepared = _store.Load(7, _settings.BaseUrl).Single(j => j.Id == id);
                    Assert.That(prepared.Phase, Is.EqualTo("Prepared"));
                    Assert.That(prepared.Files.Count, Is.EqualTo(2));
                    _batch = new SlskdBatch
                    {
                        Id = id,
                        Username = username,
                        Options = new SlskdBatchOptions { Destination = destination },
                        Transfers = files.Take(take).Select(f => new SlskdTransfer
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            Filename = f.Filename,
                            Size = f.Size,
                            State = "Completed, Succeeded",
                            BytesTransferred = f.Size
                        }).ToList()
                    };
                    return Task.FromResult(new SlskdEnqueueResult
                    {
                        Batch = _batch,
                        Failures = failures ? new List<SlskdEnqueueFailure> { new SlskdEnqueueFailure { Filename = files.Last().Filename, Message = "rejected" } } : new List<SlskdEnqueueFailure>()
                    });
                });
        }

        [Test]
        public async Task verified_completion_survives_files_moved_by_importer_and_restart()
        {
            await _subject.Download(Book(), null);
            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Completed));
            Assert.That(_store.Load(7, _settings.BaseUrl).Single().ReadyForImport, Is.True);

            _disk.Setup(d => d.FileExists(It.IsAny<string>())).Returns(false);

            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Completed));
        }

        [TestCase(400)]
        [TestCase(401)]
        [TestCase(403)]
        [TestCase(404)]
        [TestCase(429)]
        public void definitive_enqueue_rejections_are_removable_without_waiting_for_nonexistent_batch(int status)
        {
            _proxy.Setup(p => p.EnqueueBatch(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<List<SlskdFile>>(), It.IsAny<string>()))
                .ThrowsAsync(new SlskdHttpException(status));
            Assert.ThrowsAsync<DownloadClientException>(() => _subject.Download(Book(), null));
            var saved = _store.Load(7, _settings.BaseUrl).Single();
            Assert.That(saved.Phase, Is.EqualTo("Rejected"));
            Assert.That(saved.EnqueueUncertain, Is.False);

            var item = NewClient().GetItems().Single();
            Assert.That(item.Status, Is.EqualTo(DownloadItemStatus.Failed));
            NewClient().RemoveItem(item, false);
            Assert.That(_store.Load(7, _settings.BaseUrl), Is.Empty);
            _proxy.Verify(p => p.RemoveTransfer(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Test]
        public void flat_destination_layout_is_rejected_before_any_enqueue_or_journal()
        {
            _proxy.Setup(p => p.GetDownloadConfiguration(It.IsAny<ISlskdSettings>())).ReturnsAsync(
                new SlskdDownloadConfiguration { DownloadsRoot = "/downloads", Subdirectory = "{}" });
            Assert.ThrowsAsync<DownloadClientException>(() => _subject.Download(Book(), null));
            Assert.That(_store.Load(7, _settings.BaseUrl), Is.Empty);
            Assert.That(_subject.Test().IsValid, Is.False);
            _proxy.Verify(p => p.EnqueueBatch(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<List<SlskdFile>>(), It.IsAny<string>()), Times.Never);
        }

        [Test]
        public void mismatched_server_download_root_is_rejected_before_enqueue()
        {
            _proxy.Setup(p => p.GetDownloadConfiguration(It.IsAny<ISlskdSettings>())).ReturnsAsync(
                new SlskdDownloadConfiguration { DownloadsRoot = "/other", Subdirectory = "${SOURCE_DIRECTORY}" });
            Assert.ThrowsAsync<DownloadClientException>(() => _subject.Download(Book(), null));
            Assert.That(_store.Load(7, _settings.BaseUrl), Is.Empty);
        }

        [Test]
        public async Task removal_waits_for_exact_transfer_readback_instead_of_trusting_http_204()
        {
            var id = await _subject.Download(Book(), null);
            _proxy.Setup(p => p.GetTransfer(It.IsAny<ISlskdSettings>(), "peer", It.IsAny<string>()))
                .ReturnsAsync(() => new SlskdTransfer { State = "InProgress", Removed = false });
            Assert.Throws<DownloadClientException>(() => NewClient().RemoveItem(new DownloadClientItem { DownloadId = id }, false));
            Assert.That(_store.Load(7, _settings.BaseUrl).Single().Phase, Is.EqualTo("Removing"));

            _proxy.Setup(p => p.GetTransfer(It.IsAny<ISlskdSettings>(), "peer", It.IsAny<string>()))
                .ReturnsAsync(() => new SlskdTransfer { State = "Completed, Cancelled", Removed = true });
            Assert.That(NewClient().GetItems(), Is.Empty);
            Assert.That(_store.Load(7, _settings.BaseUrl), Is.Empty);
        }

        [Test]
        public async Task enqueue_is_durable_and_restart_tracks_only_owned_batch_with_isolated_output()
        {
            var id = await _subject.Download(Book(), null);
            Assert.That(_batch.Options.Destination, Is.EqualTo("readarr/" + id));
            var item = NewClient().GetItems().Single();
            Assert.That(item.Status, Is.EqualTo(DownloadItemStatus.Completed));
            Assert.That(item.Title, Is.EqualTo("Author - Book"));
            Assert.That(item.OutputPath.FullPath, Is.EqualTo("/downloads/readarr/" + id));
            Assert.That(item.DownloadClientInfo.Id, Is.EqualTo(7));
            _proxy.Verify(p => p.GetBatch(It.IsAny<ISlskdSettings>(), id), Times.Once);
            var serialized = File.ReadAllText(Directory.GetFiles(Path.Combine(_appData, "slskd-jobs"), "*.json").Single());
            Assert.That(serialized, Does.Not.Contain("secret-key"));
        }

        [TestCase(1, true)]
        [TestCase(1, false)]
        [TestCase(0, true)]
        [TestCase(2, true)]
        public void partial_enqueue_cancels_only_accepted_transfers_and_never_completes(int accepted, bool failures)
        {
            AcceptBatch(accepted, failures);
            Assert.ThrowsAsync<DownloadClientException>(async () => await _subject.Download(Book(), null));
            var saved = _store.Load(7, _settings.BaseUrl).Single();
            Assert.That(saved.Phase, Is.EqualTo("Failed"));
            _proxy.Verify(p => p.RemoveTransfer(It.IsAny<ISlskdSettings>(), "peer", It.IsAny<string>()), Times.Exactly(accepted));
            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Failed));
        }

        [Test]
        public void uncertain_post_recovers_batch_on_restart_and_cancels_instead_of_importing()
        {
            _proxy.Setup(p => p.EnqueueBatch(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<List<SlskdFile>>(), It.IsAny<string>()))
                .Returns<ISlskdSettings, string, string, List<SlskdFile>, string>((settings, id, username, files, destination) =>
                {
                    _batch = new SlskdBatch
                    {
                        Id = id,
                        Username = username,
                        Options = new SlskdBatchOptions { Destination = destination },
                        Transfers = files.Select(f => new SlskdTransfer { Id = Guid.NewGuid().ToString(), Filename = f.Filename, Size = f.Size, State = "Completed, Succeeded" }).ToList()
                    };
                    throw new IOException("lost response");
                });
            Assert.ThrowsAsync<DownloadClientException>(async () => await _subject.Download(Book(), null));
            Assert.That(_store.Load(7, _settings.BaseUrl).Single().Phase, Is.EqualTo("Prepared"));
            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Failed));
            _proxy.Verify(p => p.RemoveTransfer(It.IsAny<ISlskdSettings>(), "peer", It.IsAny<string>()), Times.Exactly(2));
        }

        [Test]
        public void uncertain_partial_batch_keeps_removal_journal_until_late_transfers_are_recovered()
        {
            var id = Guid.NewGuid().ToString("D");
            var files = Book().Release.Soulseek.Files;
            _store.Save(new SlskdOwnedJob
            {
                Id = id,
                ClientId = 7,
                BaseUrl = _settings.BaseUrl,
                Username = "peer",
                Title = "uncertain",
                CompletedDownloadRoot = "/downloads",
                Destination = "readarr/" + id,
                Files = files
            });
            _batch = new SlskdBatch
            {
                Id = id,
                Username = "peer",
                Options = new SlskdBatchOptions { Destination = "readarr/" + id },
                Transfers = new List<SlskdTransfer>
                {
                    new SlskdTransfer { Id = Guid.NewGuid().ToString(), Filename = files[0].Filename, Size = files[0].Size }
                }
            };
            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Failed));
            Assert.Throws<DownloadClientException>(() => NewClient().RemoveItem(new DownloadClientItem { DownloadId = id }, false));
            Assert.That(_store.Load(7, _settings.BaseUrl).Single().EnqueueUncertain, Is.True);
            _batch.Transfers.Add(new SlskdTransfer { Id = Guid.NewGuid().ToString(), Filename = files[1].Filename, Size = files[1].Size });
            Assert.That(NewClient().GetItems(), Is.Empty);
            Assert.That(_store.Load(7, _settings.BaseUrl), Is.Empty);
            _proxy.Verify(p => p.RemoveTransfer(It.IsAny<ISlskdSettings>(), "peer", _batch.Transfers[1].Id), Times.Once);
        }

        [Test]
        public async Task missing_selected_transfer_or_failure_prevents_success()
        {
            await _subject.Download(Book(), null);
            _batch.Transfers.RemoveAt(1);
            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Failed));
        }

        [TestCase("Completed, Errored")]
        [TestCase("Cancelled")]
        [TestCase("Completed")]
        public async Task failed_transfer_prevents_success(string state)
        {
            await _subject.Download(Book(), null);
            _batch.Transfers[1].State = state;
            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Failed));
        }

        [Test]
        public async Task succeeded_flags_wait_for_every_file_to_be_visible_at_expected_size()
        {
            await _subject.Download(Book(), null);
            _disk.Setup(d => d.GetFileSize(It.Is<string>(s => s.EndsWith("02.epub")))).Returns(0);
            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Downloading));
        }

        [Test]
        public async Task missing_batch_is_failed_and_ownership_retained()
        {
            await _subject.Download(Book(), null);
            _batch = null;
            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Failed));
            Assert.That(_store.Load(7, _settings.BaseUrl).Count, Is.EqualTo(1));
        }

        [Test]
        public async Task mismatched_batch_never_adopts_or_removes_unrelated_transfer()
        {
            await _subject.Download(Book(), null);
            var stranger = Guid.NewGuid().ToString();
            _batch.Options.Destination = "global";
            _batch.Transfers.Add(new SlskdTransfer { Id = stranger, Filename = "unrelated.epub", Size = 42 });
            Assert.That(NewClient().GetItems().Single().Status, Is.EqualTo(DownloadItemStatus.Failed));
            _proxy.Verify(p => p.RemoveTransfer(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), stranger), Times.Never);
        }

        [Test]
        public async Task instance_and_client_id_scope_are_enforced_after_restart()
        {
            await _subject.Download(Book(), null);
            var other = NewClient();
            other.Definition.Id = 8;
            Assert.That(other.GetItems(), Is.Empty);
            _settings.BaseUrl = "http://localhost:5031/slskd";
            Assert.That(NewClient().GetItems(), Is.Empty);
        }

        [Test]
        public void mismatched_indexer_instance_is_rejected_before_post()
        {
            var book = Book();
            book.Release.Soulseek.BaseUrl = "http://localhost:5030/other";
            Assert.ThrowsAsync<DownloadClientException>(async () => await _subject.Download(book, null));
            _proxy.Verify(p => p.EnqueueBatch(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<List<SlskdFile>>(), It.IsAny<string>()), Times.Never);
        }

        [TestCase("../escape.epub")]
        [TestCase("share\\..\\escape.epub")]
        [TestCase("/absolute.epub")]
        [TestCase("C:\\absolute.epub")]
        [TestCase("share\\bad?.epub")]
        [TestCase("share\\NUL.epub")]
        public void unsafe_manifest_is_rejected_before_post(string filename)
        {
            var book = Book();
            book.Release.Soulseek.Files[0].Filename = filename;
            Assert.That(async () => await _subject.Download(book, null), Throws.Exception);
            _proxy.Verify(p => p.EnqueueBatch(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<List<SlskdFile>>(), It.IsAny<string>()), Times.Never);
        }

        [Test]
        public void basename_collision_is_rejected()
        {
            var book = Book();
            book.Release.Soulseek.Files[1].Filename = "other\\01.EPUB";
            Assert.ThrowsAsync<DownloadClientException>(async () => await _subject.Download(book, null));
        }

        [TestCase("")]
        [TestCase("relative")]
        [TestCase("/downloads/../elsewhere")]
        public void invalid_root_is_rejected(string root)
        {
            _settings.CompletedDownloadRoot = root;
            Assert.That(_settings.Validate().IsValid, Is.False);
            Assert.ThrowsAsync<DownloadClientException>(async () => await _subject.Download(Book(), null));
        }

        [Test]
        public void mapping_to_a_global_folder_is_rejected_before_enqueue()
        {
            _mappings.Setup(m => m.RemapRemoteToLocal("localhost", It.IsAny<OsPath>())).Returns(new OsPath("/mapped"));
            Assert.ThrowsAsync<DownloadClientException>(async () => await _subject.Download(Book(), null));
            _proxy.Verify(p => p.EnqueueBatch(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<List<SlskdFile>>(), It.IsAny<string>()), Times.Never);
        }

        [Test]
        public void inaccessible_completed_root_is_rejected_before_enqueue()
        {
            _disk.Setup(d => d.FolderExists("/downloads")).Returns(false);
            Assert.ThrowsAsync<DownloadClientException>(async () => await _subject.Download(Book(), null));
            _proxy.Verify(p => p.EnqueueBatch(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<List<SlskdFile>>(), It.IsAny<string>()), Times.Never);
        }

        [Test]
        public async Task windows_remote_root_is_combined_using_its_own_platform_and_mapped_to_local()
        {
            _settings.CompletedDownloadRoot = "C:\\downloads";
            _mappings.Setup(m => m.RemapRemoteToLocal("localhost", It.IsAny<OsPath>())).Returns<string, OsPath>((h, p) =>
                new OsPath(p.FullPath.Replace("C:\\downloads", "/mapped").Replace('\\', '/')));
            var id = await _subject.Download(Book(), null);
            Assert.That(NewClient().GetItems().Single().OutputPath.FullPath, Is.EqualTo("/mapped/readarr/" + id));
        }

        [Test]
        public async Task remote_mapping_keeps_job_subdirectory_and_original_root_after_settings_change()
        {
            _mappings.Setup(m => m.RemapRemoteToLocal("localhost", It.IsAny<OsPath>())).Returns<string, OsPath>((h, p) => new OsPath(p.FullPath.Replace("/downloads", "/mapped")));
            var id = await _subject.Download(Book(), null);
            _settings.CompletedDownloadRoot = "/different";
            Assert.That(NewClient().GetItems().Single().OutputPath.FullPath, Is.EqualTo("/mapped/readarr/" + id));
        }

        [Test]
        public async Task removal_only_uses_owned_transfer_ids_and_never_deletes_data_even_when_requested()
        {
            var id = await _subject.Download(Book(), null);
            NewClient().RemoveItem(new DownloadClientItem { DownloadId = id, OutputPath = new OsPath("/downloads") }, true);
            Assert.That(_store.Load(7, _settings.BaseUrl), Is.Empty);
            _proxy.Verify(p => p.RemoveTransfer(It.IsAny<ISlskdSettings>(), "peer", It.IsAny<string>()), Times.Exactly(2));
            _disk.Verify(d => d.DeleteFolder(It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
            _disk.Verify(d => d.DeleteFile(It.IsAny<string>()), Times.Never);
            Assert.Throws<DownloadClientException>(() => NewClient().RemoveItem(new DownloadClientItem { DownloadId = Guid.NewGuid().ToString() }, true));
        }

        [Test]
        public async Task interrupted_removal_is_durable_and_retried_after_restart()
        {
            var id = await _subject.Download(Book(), null);
            _proxy.Setup(p => p.RemoveTransfer(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>())).ThrowsAsync(new IOException("unreachable"));
            Assert.Throws<IOException>(() => NewClient().RemoveItem(new DownloadClientItem { DownloadId = id }, false));
            Assert.That(_store.Load(7, _settings.BaseUrl).Single().Phase, Is.EqualTo("Removing"));
            _proxy.Setup(p => p.RemoveTransfer(It.IsAny<ISlskdSettings>(), It.IsAny<string>(), It.IsAny<string>())).Returns(Task.CompletedTask);
            Assert.That(NewClient().GetItems(), Is.Empty);
            Assert.That(_store.Load(7, _settings.BaseUrl), Is.Empty);
        }
    }
}
