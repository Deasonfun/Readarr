using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Core.Download.Clients.Slskd;
using NzbDrone.Core.Soulseek;

namespace NzbDrone.Core.Test.Download.DownloadClientTests.SlskdTests
{
    [TestFixture]
    public class SlskdJobStoreFixture
    {
        private string _directory;
        private Mock<IAppFolderInfo> _folders;
        private SlskdJobStore _subject;

        [SetUp]
        public void Setup()
        {
            _directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "slskd-journal-test-" + Guid.NewGuid());
            _folders = new Mock<IAppFolderInfo>();
            _folders.SetupGet(f => f.AppDataFolder).Returns(_directory);
            _subject = new SlskdJobStore(_folders.Object);
        }

        [TearDown]
        public void Cleanup()
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, true);
            }
        }

        private SlskdOwnedJob Job()
        {
            var id = Guid.NewGuid().ToString("D");
            return new SlskdOwnedJob
            {
                Id = id,
                ClientId = 1,
                BaseUrl = "http://localhost:5030/base",
                Title = "Persisted title",
                Username = "peer",
                Destination = "readarr/" + id,
                CompletedDownloadRoot = "/downloads",
                Files = new List<SlskdFile> { new SlskdFile { Filename = "dir\\a.epub", Size = 42 } }
            };
        }

        [Test]
        public void atomic_replacement_roundtrips_manifest_and_phase_after_restart()
        {
            var job = Job();
            _subject.Save(job);
            job.Phase = "Failed";
            job.Error = "partial enqueue";
            job.Transfers.Add(new SlskdTransfer { Id = Guid.NewGuid().ToString(), Filename = "dir\\a.epub", Size = 42 });
            _subject.Save(job);
            var restored = new SlskdJobStore(_folders.Object).Load(1, job.BaseUrl).Single();
            Assert.That(restored.Title, Is.EqualTo(job.Title));
            Assert.That(restored.Files.Single().Filename, Is.EqualTo("dir\\a.epub"));
            Assert.That(restored.Transfers.Single().Id, Is.EqualTo(job.Transfers.Single().Id));
            Assert.That(restored.Phase, Is.EqualTo("Failed"));
            Assert.That(Directory.GetFiles(Path.Combine(_directory, "slskd-jobs")), Has.Length.EqualTo(1));
            Assert.That(_subject.Load(2, job.BaseUrl), Is.Empty);
            Assert.That(_subject.Load(1, "http://localhost:5030/different"), Is.Empty);
        }

        [Test]
        public void abandoned_temporary_write_does_not_hide_last_atomic_journal()
        {
            var job = Job();
            _subject.Save(job);
            File.WriteAllText(Path.Combine(_directory, "slskd-jobs", job.Id + ".interrupted.tmp"), "{");
            Assert.That(new SlskdJobStore(_folders.Object).Load(1, job.BaseUrl).Single().Phase, Is.EqualTo("Prepared"));
        }

        [Test]
        public void corrupted_journal_fails_closed_instead_of_losing_ownership()
        {
            var job = Job();
            _subject.Save(job);
            File.WriteAllText(Path.Combine(_directory, "slskd-jobs", job.Id + ".json"), "{");
            Assert.That(() => _subject.Load(1, job.BaseUrl), Throws.Exception);
        }

        [TestCase("../elsewhere")]
        [TestCase("/downloads")]
        [TestCase("readarr/different-id")]
        public void persisted_unsafe_destination_fails_closed(string destination)
        {
            var job = Job();
            job.Destination = destination;
            _subject.Save(job);
            Assert.Throws<InvalidDataException>(() => _subject.Load(1, job.BaseUrl));
        }

        [Test]
        public void invalid_identifier_cannot_escape_journal_directory()
        {
            var job = Job();
            job.Id = "../elsewhere";
            Assert.Throws<InvalidDataException>(() => _subject.Save(job));
            Assert.Throws<InvalidDataException>(() => _subject.Delete(job.Id));
        }
    }
}
