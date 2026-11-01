using System;
using System.Collections.Generic;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Download;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Blocklisting
{
    [TestFixture]
    public class BlocklistServiceFixture : CoreTest<BlocklistService>
    {
        private DownloadFailedEvent _event;

        [SetUp]
        public void Setup()
        {
            _event = new DownloadFailedEvent
            {
                AuthorId = 12345,
                BookIds = new List<int> { 1 },
                Quality = new QualityModel(Quality.MP3),
                SourceTitle = "author.name.book.title",
                DownloadClient = "SabnzbdClient",
                DownloadId = "Sabnzbd_nzo_2dfh73k"
            };

            _event.Data.Add("publishedDate", DateTime.UtcNow.ToString("s") + "Z");
            _event.Data.Add("size", "1000");
            _event.Data.Add("indexer", "nzbs.org");
            _event.Data.Add("protocol", "1");
            _event.Data.Add("message", "Marked as failed");
        }

        [Test]
        public void should_preserve_soulseek_identity_from_failed_grab_history()
        {
            _event.Data["protocol"] = "3";
            _event.Data["guid"] = "slskd:peer-a-manifest";

            Subject.Handle(_event);

            Mocker.GetMock<IBlocklistRepository>().Verify(r => r.Insert(It.Is<Blocklist>(b =>
                b.Protocol == DownloadProtocol.Soulseek && b.ReleaseGuid == "slskd:peer-a-manifest")), Times.Once());
        }

        [TestCase("slskd:peer-a-manifest", true)]
        [TestCase("slskd:peer-b-manifest", false)]
        public void should_only_block_same_soulseek_manifest(string guid, bool blocked)
        {
            Mocker.GetMock<IBlocklistRepository>().Setup(r => r.BlocklistedByTitle(123, "Author - Book.epub"))
                .Returns(new List<Blocklist>
                {
                    new Blocklist { Protocol = DownloadProtocol.Soulseek, ReleaseGuid = "slskd:peer-a-manifest" }
                });

            Subject.Blocklisted(123, new ReleaseInfo
            {
                Title = "Author - Book.epub",
                Guid = guid,
                DownloadProtocol = DownloadProtocol.Soulseek
            }).Should().Be(blocked);
        }

        [Test]
        public void should_add_to_repository()
        {
            Subject.Handle(_event);

            Mocker.GetMock<IBlocklistRepository>()
                .Verify(v => v.Insert(It.Is<Blocklist>(b => b.BookIds == _event.BookIds)), Times.Once());
        }

        [Test]
        public void should_add_to_repository_missing_size_and_protocol()
        {
            Subject.Handle(_event);

            _event.Data.Remove("size");
            _event.Data.Remove("protocol");

            Mocker.GetMock<IBlocklistRepository>()
                .Verify(v => v.Insert(It.Is<Blocklist>(b => b.BookIds == _event.BookIds)), Times.Once());
        }
    }
}
