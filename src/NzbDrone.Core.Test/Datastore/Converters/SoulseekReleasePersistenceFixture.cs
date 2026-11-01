using System.Collections.Generic;
using System.Data;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Datastore.Converters;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Delay;
using NzbDrone.Core.Soulseek;

namespace NzbDrone.Core.Test.Datastore.Converters
{
    [TestFixture]
    public class SoulseekReleasePersistenceFixture
    {
        [Test]
        public void should_roundtrip_peer_and_manifest_through_pending_release_converter()
        {
            var release = new ReleaseInfo
            {
                Guid = "slskd:stable-manifest",
                DownloadProtocol = DownloadProtocol.Soulseek,
                PublishDate = new System.DateTime(2026, 1, 2, 3, 4, 5, System.DateTimeKind.Utc),
                Title = "Author - Book.epub",
                Soulseek = new SoulseekRelease
                {
                    BaseUrl = "https://slskd.example/base",
                    Username = "a peer & unicode é",
                    Files = new List<SlskdFile>
                    {
                        new SlskdFile { Filename = @"Books\Author - Book.epub", Size = 9000000000, Extension = "epub" }
                    }
                }
            };
            var parameter = new Mock<IDbDataParameter>();
            parameter.SetupProperty(p => p.Value);
            var converter = new EmbeddedDocumentConverter<ReleaseInfo>();

            converter.SetValue(parameter.Object, release);
            var restored = converter.Parse(parameter.Object.Value);

            restored.Should().BeEquivalentTo(release, options => options.Excluding(r => r.AgeMinutes)
                .Excluding(r => r.AgeHours).Excluding(r => r.Age));
            restored.Soulseek.Files[0].Size.Should().Be(9000000000);
        }

        [Test]
        public void should_read_old_release_without_soulseek_manifest()
        {
            var release = new EmbeddedDocumentConverter<ReleaseInfo>().Parse(
                "{\"title\":\"An existing release\",\"downloadProtocol\":\"usenet\"}");

            release.DownloadProtocol.Should().Be(DownloadProtocol.Usenet);
            release.Soulseek.Should().BeNull();
        }

        [TestCase(DownloadProtocol.Usenet, 10)]
        [TestCase(DownloadProtocol.Torrent, 20)]
        [TestCase(DownloadProtocol.Soulseek, 0)]
        public void soulseek_should_not_inherit_usenet_delay(DownloadProtocol protocol, int expected)
        {
            new DelayProfile { UsenetDelay = 10, TorrentDelay = 20 }.GetProtocolDelay(protocol).Should().Be(expected);
        }
    }
}
