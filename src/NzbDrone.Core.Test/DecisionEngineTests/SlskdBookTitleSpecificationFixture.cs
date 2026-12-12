using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.DecisionEngine.Specifications.Search;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Test.DecisionEngineTests
{
    [TestFixture]
    public class SlskdBookTitleSpecificationFixture
    {
        [TestCase("Diary of a Wimpy Kid", "Jeff Kinney", "Kinney, Jeff - (2021) [Diary of a Wimpy Kid 16] - Big Shot (ENG) [EPUB]", false)]
        [TestCase("Diary of a Wimpy Kid", "Jeff Kinney", "Jeff Kinney - Diary of a Wimpy Kid (2007) [EPUB]", true)]
        [TestCase("Diary of a Wimpy Kid", "Jeff Kinney", "Diary of a Wimpy Kid - Kinney, Jeff [EPUB]", true)]
        [TestCase("Diary of a Wimpy Kid", "Jeff Kinney", "Diary of a Wimpy Kid Collection 13 Books [EPUB]", false)]
        [TestCase("Diary of a Wimpy Kid", "Jeff Kinney", "Jeff Kinney - Diary of a Wimpy Kid 16 Big Shot [EPUB]", false)]
        [TestCase("Big Shot", "Jeff Kinney", "Kinney, Jeff - (2021) [Diary of a Wimpy Kid 16] - Big Shot (ENG) [EPUB]", true)]
        [TestCase("A Game of Thrones", "George R.R. Martin", "George R. R. Martin - Fire & Blood 300 Years Before A Game of Thrones (A Targaryen History) [M4B]", false)]
        [TestCase("A Game of Thrones", "George R.R. Martin", "George R. R. Martin - A Game of Thrones [M4B]", true)]
        [TestCase("The Stranger", "Albert Camus", "Stranger - Albert Camus [EPUB]", true)]
        [TestCase("The Stranger", "Albert Camus", "The Stranger - Harlan Coben [EPUB]", false)]
        [TestCase("1984", "George Orwell", "George Orwell - 1984 [EPUB]", true)]
        [TestCase("Été", "Albert Camus", "Albert Camus - Ete [EPUB]", true)]
        [TestCase("The Castle", "Franz Kafka", "The Castle {Allan Corduner} [MP3]", true)]
        [TestCase("The Castle", "Franz Kafka", "The Castle (Unabridged) [M4B]", true)]
        [TestCase("The Castle", "Franz Kafka", "Franz Kafka  The Castle [MP3]", true)]
        [TestCase("The Castle", "Franz Kafka", "FranzKafka The Castle [MP3]", true)]
        [TestCase("The Castle", "Franz Kafka", "The Castle (1926) Audiobook [MP3]", true)]
        [TestCase("The Castle", "Franz Kafka", "Tangerine Dream - Franz Kafka The Castle (2013) [FLAC]", false)]
        [TestCase("The Castle", "Franz Kafka", "Kafka, Franz - The Trial [MP3]", false)]
        public void should_require_a_confident_title_not_just_series_text(string requested, string author, string release, bool accepted)
        {
            var subject = new SlskdBookTitleSpecification();
            var criteria = new BookSearchCriteria { BookTitle = requested, Author = new Author { Name = author } };
            var remote = new RemoteBook { Release = new ReleaseInfo { Title = release, DownloadProtocol = DownloadProtocol.Soulseek } };

            Assert.That(subject.IsSatisfiedBy(remote, criteria).Accepted, Is.EqualTo(accepted));
        }

        [TestCase(DownloadProtocol.Usenet)]
        [TestCase(DownloadProtocol.Torrent)]
        public void should_not_change_other_protocols(DownloadProtocol protocol)
        {
            var remote = new RemoteBook { Release = new ReleaseInfo { Title = "Different title", DownloadProtocol = protocol } };
            var criteria = new BookSearchCriteria { BookTitle = "Requested title" };
            Assert.That(new SlskdBookTitleSpecification().IsSatisfiedBy(remote, criteria).Accepted, Is.True);
        }
    }
}
