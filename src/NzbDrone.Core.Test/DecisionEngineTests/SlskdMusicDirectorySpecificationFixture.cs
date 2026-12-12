using System.Collections.Generic;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.DecisionEngine.Specifications.Search;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Soulseek;

namespace NzbDrone.Core.Test.DecisionEngineTests
{
    [TestFixture]
    public class SlskdMusicDirectorySpecificationFixture
    {
        [TestCase(@"music\Tangerine Dream\Franz Kafka - The Castle (2013)\01 - Approaching Snowy Village.flac", false)]
        [TestCase("MUSIC/Tangerine Dream/The Castle/01.FLAC", false)]
        [TestCase("Albums/Artist/The Castle/track.mp3", false)]
        [TestCase("Soundtracks/Artist/track.m4a", false)]
        [TestCase("Books/Franz Kafka/The Castle/01.flac", true)]
        [TestCase("Music/Audiobooks/Franz Kafka/The Castle/01.mp3", true)]
        [TestCase("Music/Audio Books/Franz Kafka/The Castle/01.mp3", true)]
        [TestCase("Music/Spoken Word/Franz Kafka/The Castle/01.mp3", true)]
        [TestCase("Audiobooks/The Music of Chance/01.mp3", true)]
        [TestCase("Music/Composer biography.epub", true)]
        public void should_distinguish_music_folders_from_audiobook_evidence_even_without_search_criteria(string filename, bool accepted)
        {
            var release = new ReleaseInfo
            {
                Title = "Franz Kafka - The Castle (2013) [FLAC]",
                DownloadProtocol = DownloadProtocol.Soulseek,
                Soulseek = new SoulseekRelease { Files = new List<SlskdFile> { new SlskdFile { Filename = filename } } }
            };
            Assert.That(new SlskdMusicDirectorySpecification().IsSatisfiedBy(new RemoteBook { Release = release }, null).Accepted, Is.EqualTo(accepted));
        }

        [TestCase(DownloadProtocol.Torrent)]
        [TestCase(DownloadProtocol.Usenet)]
        public void should_not_change_other_protocols(DownloadProtocol protocol)
        {
            var remote = new RemoteBook
            {
                Release = new ReleaseInfo
                {
                    DownloadProtocol = protocol,
                    Soulseek = new SoulseekRelease { Files = new List<SlskdFile> { new SlskdFile { Filename = "Music/Artist/track.flac" } } }
                }
            };
            Assert.That(new SlskdMusicDirectorySpecification().IsSatisfiedBy(remote, null).Accepted, Is.True);
        }

        [TestCase("Music/Franz Kafka/The Castle/Chapter 03.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle/01 - Chapter 03.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle/Part 2.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle/The Castle {Allan Corduner}.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle/The Castle {Allan Corduner}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle/The Castle (Unabridged)/01 - Opening.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle/The Castle.m4b", true)]
        [TestCase("Music/Franz Kafka/The Castle/The Castle.m4a", false)]
        [TestCase("Music/Franz Kafka/The Castle/The Castle {Allan Corduner}.m4a", true)]
        [TestCase(@"music\Tangerine Dream\2013 - Franz Kafka - The Castle (Eastgate 065CD, Germany)\01 - Approaching Snowy Village.m4a", false)]
        [TestCase(@"Albums\Tangerine Dream\2013 - Franz Kafka The Castle\Tangerine Dream - 2013 - Franz Kafka The Castle - 1-01 - Approaching Snowy Village.m4a", false)]
        [TestCase(@"shared2\Tangerine Dream\Albums\2013 - Franz Kafka - The Castle (Eastgate 065CD, Germany)\02 - Odd Welcome.m4a", false)]
        [TestCase("Music/Artist/The Castle/Chapter 03.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle/01 - The Castle.mp3", false)]
        [TestCase("music/Tangerine Dream/Franz Kafka - The Castle (2013)/01 - Approaching Snowy Village.flac", false)]
        [TestCase("music/Tangerine Dream/Franz Kafka - The Castle (2013)/01 - Approaching Snowy Village.mp3", false)]
        [TestCase("Music/Tangerine Dream/Franz Kafka - The Castle (2013)/02 - The Castle.mp3", false)]
        [TestCase("music/Tangerine Dream/Franz Kafka - The Castle (2013)/CD1/01.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle {Deluxe Edition}/track.mp3", false)]
        public void should_accept_positive_audiobook_evidence_in_music_folders(string filename, bool accepted)
        {
            var release = new ReleaseInfo
            {
                Title = "Franz Kafka - The Castle (2013) [FLAC]",
                DownloadProtocol = DownloadProtocol.Soulseek,
                Soulseek = new SoulseekRelease { Files = new List<SlskdFile> { new SlskdFile { Filename = filename } } }
            };

            var remoteBook = new RemoteBook
            {
                Release = release,
                ParsedBookInfo = new ParsedBookInfo { AuthorName = "Franz Kafka", BookTitle = "The Castle" },
                Author = new Author { Name = "Franz Kafka" }
            };

            Assert.That(new SlskdMusicDirectorySpecification().IsSatisfiedBy(remoteBook, null).Accepted, Is.EqualTo(accepted));
        }
    }
}
