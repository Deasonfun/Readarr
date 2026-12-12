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

        // A narrator tag is often on the album folder while the leaf folder is a disc. Every
        // path segment must be scanned, not just the leaf (F1).
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/Disc 1/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/Disc 1/Disc 2/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/CD1/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Read by Allan Corduner}/Disc 2/03.mp3", true)]

        // Upper-case brace tags.
        [TestCase("Music/Franz Kafka/The Castle/{Vinyl}/01.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle/{Live at Leeds}/02.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle/{Bonus Tracks}/01.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle (2013)/{Remastered}/01.mp3", false)]

        // Two capitalised words are not enough on their own: the denylist wins, but a real
        // two-word narrator name such as "Stephen Fry" is still accepted.
        [TestCase("Music/Franz Kafka/The Castle {Stephen Fry}/01.mp3", true)]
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

        // The acceptance criteria name a brace tag on the file itself
        // (".../01 - The Castle {Vinyl}.mp3"): the file-name half of the tag scan must reject
        // packaging vocabulary just like a folder does, and a cued credit must survive any case
        // and any number of narrators.
        [TestCase("Music/Tangerine Dream/Franz Kafka - The Castle/01 - The Castle {Vinyl}.mp3", false)]
        [TestCase("Music/Tangerine Dream/Franz Kafka - The Castle/01 - The Castle {Live}.mp3", false)]
        [TestCase("Music/Tangerine Dream/Franz Kafka - The Castle/01 - The Castle {Box Set}.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle/The Castle {Read by allan corduner}.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle/The Castle {David de Vries}.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle/The Castle {Simon Vance (narrator)}.mp3", true)]
        public void should_judge_file_level_brace_tags(string filename, bool accepted)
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

        // An explicit "Read by / Narrated by / Narrator:" cue is a declaration by the release, so
        // it is accepted regardless of case, particles, role annotations or several narrators.
        // These all regressed to false at 570706294 and were true at the parent commit.
        [TestCase("Music/Franz Kafka/The Castle {Read by allan corduner}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Read by David de Vries}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {David de Vries}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Read by Allan Corduner and Simon Vance}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Simon Vance (narrator)}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {allan corduner}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner and Simon Vance}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Narrator: simon vance}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner, read by}/01.mp3", true)]
        public void should_accept_explicit_narrator_credits_in_any_shape(string filename, bool accepted)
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

        // Scanning every segment must not let share-root / genre / library decoration stand in for
        // narration: above the album folder only an explicitly cued tag counts. All of these were
        // accepted at 570706294 and are pure music trees.
        [TestCase("Music/{Various Artists}/Tangerine Dream/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("Music/{My Music}/Tangerine Dream/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("Music/{To Sort}/Tangerine Dream/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("{My Collection}/Music/Tangerine Dream/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("Music/Tangerine Dream/{Electronic Pioneers}/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("Music/{various artists}/Tangerine Dream/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("Music/{Unsorted}/Tangerine Dream/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("Music/Tangerine Dream/{Allan Corduner}/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("Music/{Read by Allan Corduner}/Tangerine Dream/Franz Kafka - The Castle (2013)/01.mp3", true)]
        public void should_only_trust_ancestor_brace_tags_when_they_carry_a_narrator_cue(string filename, bool accepted)
        {
            var release = new ReleaseInfo
            {
                Title = "Tangerine Dream - Franz Kafka - The Castle (2013) [FLAC]",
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

        // H-086: a bare narrator tag is trusted whenever no non-container folder exists beneath
        // it. Packaging shapes beyond a plain "Disc N" — "of N" totals, "N-M" ranges, spelled
        // ordinals, format/quality folders, grouping folders — no longer demote the tagged album
        // folder into the cue-only ancestor zone.
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/Disc 1 of 2/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/Disc 1-2/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/Part One/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/MP3/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/FLAC/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/320/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/V0/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/Tracks/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/Book 1/01.mp3", true)]

        // The rule stated in the class comment, tested directly: one non-packaging folder beneath
        // the tagged folder makes the tag decoration, not an album credit.
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/Greatest Hits/01.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle {Allan Corduner}/Disc 1/Bonus Album/01.mp3", false)]
        public void should_trust_bare_narrator_tags_when_only_packaging_folders_sit_beneath(string filename, bool accepted)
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

        // H-086: "Performed by" is music-credit wording for the artist-album relationship, not a
        // narrator cue, and a cued tag no longer bypasses the packaging denylist — the credited
        // name has to survive the same gates as a bare name. Genuine audiobook cues still work
        // anywhere, including under packaging folders.
        [TestCase("Music/{Performed by Tangerine Dream}/Tangerine Dream/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("Music/Tangerine Dream/{Performed by Tangerine Dream}/Franz Kafka - The Castle (2013)/01.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle {Performed by Tangerine Dream}/01.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle {Read by Various Artists}/01.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle {Narrated by Various Artists}/01.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle {Narrators}/01.mp3", false)]
        [TestCase("Music/Franz Kafka/The Castle {Narrated by Allan Corduner}/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Read by Simon Vance}/Disc 1 of 2/01.mp3", true)]
        [TestCase("Music/Franz Kafka/The Castle {Read by Allan Corduner and Simon Vance}/MP3/01.mp3", true)]
        public void should_gate_cued_tags_and_reject_music_credit_wording(string filename, bool accepted)
        {
            var release = new ReleaseInfo
            {
                Title = "Tangerine Dream - Franz Kafka - The Castle (2013) [FLAC]",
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

        // Packaging/edition vocabulary of the same shape as a two- or three-word name. Every one
        // of these was accepted as narrator evidence at 570706294 and must be rejected.
        [TestCase("{Box Set}")]
        [TestCase("{US Import}")]
        [TestCase("{Japan Press}")]
        [TestCase("{Radio Broadcast}")]
        [TestCase("{Audience Recording}")]
        [TestCase("{Web Rip}")]
        [TestCase("{Scene Release}")]
        [TestCase("{High Quality}")]
        [TestCase("{Part One}")]
        [TestCase("{Volume One}")]
        [TestCase("{Various Artists}")]
        [TestCase("{Limited Box}")]
        [TestCase("{Excellent Quality}")]
        [TestCase("{First Press}")]
        [TestCase("{Gatefold}")]
        [TestCase("{Original Album}")]
        [TestCase("{Full Album}")]
        [TestCase("{Anthology}")]
        [TestCase("{Collection}")]
        [TestCase("{Complete}")]
        [TestCase("{Soundboard}")]
        [TestCase("{Lossless}")]
        [TestCase("{Disc One}")]
        [TestCase("{Promo Copy}")]
        [TestCase("{Retail}")]
        [TestCase("{Reissue}")]
        [TestCase("{Mono Mix}")]
        [TestCase("{Stereo Mix}")]
        [TestCase("{Special Edition}")]
        [TestCase("{Album Version}")]
        [TestCase("{Remastered Version}")]
        [TestCase("{Bonus CD}")]
        public void should_reject_packaging_brace_tags_as_narrator_evidence(string tag)
        {
            var filename = $"Music/Tangerine Dream/Franz Kafka - The Castle (2013)/{tag}/01.mp3";

            var release = new ReleaseInfo
            {
                Title = "Tangerine Dream - Franz Kafka - The Castle (2013) [FLAC]",
                DownloadProtocol = DownloadProtocol.Soulseek,
                Soulseek = new SoulseekRelease { Files = new List<SlskdFile> { new SlskdFile { Filename = filename } } }
            };

            var remoteBook = new RemoteBook
            {
                Release = release,
                ParsedBookInfo = new ParsedBookInfo { AuthorName = "Franz Kafka", BookTitle = "The Castle" },
                Author = new Author { Name = "Franz Kafka" }
            };

            Assert.That(new SlskdMusicDirectorySpecification().IsSatisfiedBy(remoteBook, null).Accepted, Is.False);
        }
    }
}
