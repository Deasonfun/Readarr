using System;
using System.Linq;
using NUnit.Framework;
using NzbDrone.Core.Indexers.Slskd;
using NzbDrone.Core.Soulseek;

namespace NzbDrone.Core.Test.IndexerTests.SlskdTests
{
    [TestFixture]
    public class SlskdReleaseBuilderFixture
    {
        private static readonly DateTime Discovered = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        private static SlskdFile File(string path, long size = 100)
        {
            return new SlskdFile { Filename = path, Size = size, Extension = "untrusted" };
        }

        [TestCase("epub")]
        [TestCase("mobi")]
        [TestCase("azw3")]
        [TestCase("pdf")]
        [TestCase("fb2")]
        [TestCase("EPUB")]
        public void should_accept_supported_ebooks(string extension)
        {
            Assert.That(SlskdReleaseBuilder.IsEbook(File("Books\\Actual Author - Actual Book." + extension)), Is.True);
        }

        [TestCase("mp3")]
        [TestCase("m4b")]
        [TestCase("flac")]
        [TestCase("opus")]
        [TestCase("m4a")]
        public void should_accept_supported_audio(string extension)
        {
            Assert.That(SlskdReleaseBuilder.IsAudio(File("Books\\Actual Book\\01." + extension)), Is.True);
            Assert.That(SlskdReleaseBuilder.IsEbook(File("Books\\Actual Book\\01." + extension)), Is.False);
        }

        [TestCase("exe")]
        [TestCase("zip")]
        [TestCase("torrent")]
        [TestCase("jpg")]
        [TestCase("part")]
        public void should_exclude_unsupported_extensions_and_extension_spoofing(string extension)
        {
            var file = File("Books\\Book." + extension);
            file.Extension = "epub";
            Assert.That(SlskdReleaseBuilder.IsEbook(file), Is.False);
            Assert.That(SlskdReleaseBuilder.IsAudio(file), Is.False);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" ")]
        [TestCase("Books\\..\\Book.epub")]
        [TestCase("Books\\.\\Book.epub")]
        [TestCase("Books\\\\Book.epub")]
        [TestCase("/Books/Book.epub")]
        [TestCase("C:\\Books\\Book.epub")]
        [TestCase("Books/Book\n.epub")]
        [TestCase("Books/Book?.epub")]
        [TestCase("Books/")]
        public void should_reject_malformed_peer_paths(string path)
        {
            Assert.That(SlskdReleaseBuilder.IsEbook(File(path)), Is.False);
            Assert.That(SlskdReleaseBuilder.Ebook("http://localhost:5030", "peer", File(path), Discovered), Is.Null);
        }

        [Test]
        public void should_handle_peer_separators_independent_of_host_os()
        {
            Assert.That(SlskdReleaseBuilder.TryPath("Books/Author/Book.epub", out var directory, out var leaf), Is.True);
            Assert.That(directory, Is.EqualTo("Books\\Author"));
            Assert.That(leaf, Is.EqualTo("Book.epub"));
        }

        [Test]
        public void should_preserve_actual_ebook_title_and_manifest_without_credentials()
        {
            var release = SlskdReleaseBuilder.Ebook("https://slskd.example/prefix", "peer", File("Books\\Other Author - Other Book.epub", 1234), Discovered);
            Assert.That(release.Title, Is.EqualTo("Other Author - Other Book [EPUB]"));
            Assert.That(release.Size, Is.EqualTo(1234));
            Assert.That(release.PublishDate, Is.EqualTo(Discovered));
            Assert.That(release.Container, Is.EqualTo("epub"));
            Assert.That(release.Soulseek.BaseUrl, Is.EqualTo("https://slskd.example/prefix"));
            Assert.That(release.Soulseek.Username, Is.EqualTo("peer"));
            Assert.That(release.Soulseek.Files.Single().Filename, Is.EqualTo("Books\\Other Author - Other Book.epub"));
            Assert.That(release.Guid, Does.Match("^slskd:[a-f0-9]{64}$"));
            Assert.That(release.DownloadUrl, Does.Match("^slskd://release/[a-f0-9]{64}$"));
            Assert.That(release.DownloadUrl, Does.Not.Contain("peer"));
        }

        [Test]
        public void should_expand_one_chapter_hit_to_complete_browsed_folder()
        {
            var hit = File("Books\\Actual Book\\01.mp3");
            var other = File("Books\\Actual Book\\02.mp3", 200);
            var releases = SlskdReleaseBuilder.AudioDirectory("http://localhost:5030", "peer", "Books\\Actual Book", new[] { hit }, new[] { hit, other, File("Books\\Actual Book\\cover.jpg") }, Discovered).ToList();
            Assert.That(releases.Count, Is.EqualTo(1));
            Assert.That(releases[0].Title, Is.EqualTo("Actual Book [MP3]"));
            Assert.That(releases[0].Size, Is.EqualTo(300));
            Assert.That(releases[0].Soulseek.Files.Select(f => f.Filename), Is.EqualTo(new[] { hit.Filename, other.Filename }));
        }

        [Test]
        public void should_not_treat_a_search_hit_as_a_complete_audiobook_without_browse()
        {
            var hit = File("Books\\Actual Book\\01.mp3");
            Assert.That(SlskdReleaseBuilder.AudioDirectory("http://localhost", "peer", "Books\\Actual Book", new[] { hit }, null, Discovered), Is.Empty);
            Assert.That(SlskdReleaseBuilder.AudioDirectory("http://localhost", "peer", "Books\\Actual Book", new[] { hit }, Array.Empty<SlskdFile>(), Discovered), Is.Empty);
        }

        [TestCase("01.mp3")]
        [TestCase("Chapter 01.mp3")]
        [TestCase("Actual Book - Chapter 01.m4b")]
        public void should_reject_a_single_chapter_even_after_successful_directory_browse(string name)
        {
            var hit = File(@"Books\Actual Book\" + name);
            Assert.That(SlskdReleaseBuilder.AudioDirectory("http://localhost", "peer", @"Books\Actual Book", new[] { hit }, new[] { hit }, Discovered), Is.Empty);
        }

        [Test]
        public void should_accept_a_standalone_named_audio_file_after_browse()
        {
            var hit = File(@"Books\Actual Book\Actual Book.m4b");
            var release = SlskdReleaseBuilder.AudioDirectory("http://localhost", "peer", @"Books\Actual Book", new[] { hit }, new[] { hit }, Discovered).Single();
            Assert.That(release.Title, Is.EqualTo("Actual Book [M4B]"));
        }

        [Test]
        public void should_require_browse_to_include_exact_matching_hit_and_size()
        {
            var hit = File("Books\\Actual Book\\01.mp3");
            Assert.That(SlskdReleaseBuilder.AudioDirectory("http://localhost", "peer", "Books\\Actual Book", new[] { hit }, new[] { File(hit.Filename, 99) }, Discovered), Is.Empty);
        }

        [TestCase("Books\\Different Book\\02.mp3")]
        [TestCase("Books\\Actual Book\\CD2\\02.mp3")]
        [TestCase("Books\\Actual Book\\..\\02.mp3")]
        public void should_reject_cross_directory_or_malformed_manifests(string otherPath)
        {
            var hit = File("Books\\Actual Book\\01.mp3");
            Assert.That(SlskdReleaseBuilder.AudioDirectory("http://localhost", "peer", "Books\\Actual Book", new[] { hit }, new[] { hit, File(otherPath) }, Discovered), Is.Empty);
        }

        [TestCase("CD1")]
        [TestCase("Disc 02")]
        [TestCase("Audiobooks")]
        [TestCase("mp3")]
        [TestCase("Actual Book sample")]
        public void should_not_present_generic_or_partial_folders_as_whole_books(string folder)
        {
            var directory = "Books\\" + folder;
            var hit = File(directory + "\\01.mp3");
            Assert.That(SlskdReleaseBuilder.AudioDirectory("http://localhost", "peer", directory, new[] { hit }, new[] { hit }, Discovered), Is.Empty);
        }

        [Test]
        public void should_split_alternative_encodings_and_never_include_non_audio_files()
        {
            var mp3 = File(@"Books\Actual Book\01.mp3");
            var flac = File(@"Books\Actual Book\01.flac");
            var releases = SlskdReleaseBuilder.AudioDirectory("http://localhost", "peer", @"Books\Actual Book", new[] { mp3 }, new[] { mp3, flac, File(@"Books\Actual Book\02.mp3"), File(@"Books\Actual Book\02.flac"), File(@"Books\Actual Book\cover.jpg") }, Discovered).ToList();
            Assert.That(releases.Count, Is.EqualTo(2));
            Assert.That(releases.All(r => r.Soulseek.Files.Count == 2), Is.True);
        }

        [Test]
        public void should_make_stable_ids_independent_of_order_url_or_discovery_time()
        {
            var first = File("Books\\Actual Book\\01.mp3");
            var second = File("Books\\Actual Book\\02.mp3");
            var a = SlskdReleaseBuilder.AudioDirectory("http://one", "peer", "Books\\Actual Book", new[] { first }, new[] { first, second, first }, Discovered).Single();
            var b = SlskdReleaseBuilder.AudioDirectory("http://two", "peer", "Books\\Actual Book", new[] { second }, new[] { second, first }, Discovered.AddDays(2)).Single();
            Assert.That(a.Guid, Is.EqualTo(b.Guid));
            Assert.That(a.DownloadUrl, Is.EqualTo(b.DownloadUrl));
        }

        [Test]
        public void should_distinguish_peers_paths_and_sizes_in_identity()
        {
            var a = SlskdReleaseBuilder.Ebook("http://one", "peer", File("Books\\Book.epub"), Discovered);
            var b = SlskdReleaseBuilder.Ebook("http://one", "other", File("Books\\Book.epub"), Discovered);
            var c = SlskdReleaseBuilder.Ebook("http://one", "peer", File("Elsewhere\\Book.epub"), Discovered);
            var d = SlskdReleaseBuilder.Ebook("http://one", "peer", File("Books\\Book.epub", 200), Discovered);
            Assert.That(new[] { a.Guid, b.Guid, c.Guid, d.Guid }.Distinct().Count(), Is.EqualTo(4));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void should_reject_empty_or_negative_sized_files(long size)
        {
            Assert.That(SlskdReleaseBuilder.Ebook("http://one", "peer", File("Book.epub", size), Discovered), Is.Null);
        }

        [Test]
        public void should_reject_total_size_overflow()
        {
            var first = File("Books\\Actual Book\\01.mp3", long.MaxValue);
            var second = File("Books\\Actual Book\\02.mp3");
            Assert.That(SlskdReleaseBuilder.AudioDirectory("http://one", "peer", "Books\\Actual Book", new[] { first }, new[] { first, second }, Discovered), Is.Empty);
        }
    }
}
