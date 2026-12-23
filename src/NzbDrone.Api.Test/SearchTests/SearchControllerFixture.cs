using System.Collections.Generic;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.MediaCover;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.Organizer;
using NzbDrone.Test.Common;
using Readarr.Api.V1.Search;

namespace NzbDrone.Api.Test.SearchTests
{
    [TestFixture]
    public class SearchControllerFixture : TestBase
    {
        private SearchController _controller;

        [SetUp]
        public void Setup()
        {
            Mocker.GetMock<IBuildFileNames>()
                .Setup(s => s.GetAuthorFolder(It.IsAny<Author>(), It.IsAny<NamingConfig>()))
                .Returns("Frank Herbert");

            Mocker.GetMock<IMapCoversToLocal>()
                .Setup(s => s.ConvertToLocalUrls(It.IsAny<int>(), It.IsAny<MediaCoverEntity>(), It.IsAny<IEnumerable<MediaCover>>()));

            _controller = new SearchController(
                Mocker.GetMock<ISearchForNewEntity>().Object,
                Mocker.GetMock<IBuildFileNames>().Object,
                Mocker.GetMock<IMapCoversToLocal>().Object);
        }

        private static AuthorMetadata GivenAuthorMetadata()
        {
            return new AuthorMetadata
            {
                ForeignAuthorId = "hc:123",
                Name = "Frank Herbert",
                SortNameLastFirst = "Herbert Frank"
            };
        }

        private static Author GivenAuthor(AuthorMetadata metadata)
        {
            return new Author
            {
                Metadata = metadata,
                ForeignAuthorId = "hc:123",
                Books = new List<Book>(),
                Series = new List<Series>()
            };
        }

        private static Book GivenBook(AuthorMetadata metadata)
        {
            return new Book
            {
                ForeignBookId = "hc:77",
                Title = "Dune",
                AuthorMetadata = metadata,
                Author = new Author
                {
                    Metadata = metadata
                },
                Editions = new List<Edition>
                {
                    new Edition
                    {
                        Monitored = true,
                        Overview = "Dune overview"
                    }
                }
            };
        }

        [Test]
        public void should_return_only_books_when_book_only_is_true()
        {
            var metadata = GivenAuthorMetadata();
            var book = GivenBook(metadata);

            Mocker.GetMock<ISearchForNewEntity>()
                .Setup(s => s.SearchForNewEntity("Dune", true))
                .Returns(new List<object> { book });

            var results = _controller.Search("Dune", true) as List<SearchResource>;

            results.Should().NotBeNull();
            results.Should().HaveCount(1);
            results[0].Author.Should().BeNull();
            results[0].Book.Should().NotBeNull();
            results[0].Book.ForeignBookId.Should().Be("hc:77");
            results[0].Book.Overview.Should().Be("Dune overview");
            results[0].Book.Author.Should().NotBeNull();
            results[0].Book.Author.ForeignAuthorId.Should().Be("hc:123");
            results[0].Book.Author.Folder.Should().Be("Frank Herbert");

            Mocker.GetMock<ISearchForNewEntity>()
                .Verify(s => s.SearchForNewEntity("Dune", true), Times.Once());
        }

        [Test]
        public void should_return_authors_then_books_when_book_only_is_omitted()
        {
            var metadata = GivenAuthorMetadata();
            var author = GivenAuthor(metadata);
            var book = GivenBook(metadata);

            Mocker.GetMock<ISearchForNewEntity>()
                .Setup(s => s.SearchForNewEntity("Dune", false))
                .Returns(new List<object> { author, book });

            var results = _controller.Search("Dune") as List<SearchResource>;

            results.Should().NotBeNull();
            results.Should().HaveCount(2);
            results[0].Author.Should().NotBeNull();
            results[0].Author.ForeignAuthorId.Should().Be("hc:123");
            results[0].Book.Should().BeNull();
            results[1].Author.Should().BeNull();
            results[1].Book.Should().NotBeNull();
            results[1].Book.ForeignBookId.Should().Be("hc:77");
            results[1].Book.Author.Should().NotBeNull();
            results[1].Book.Author.ForeignAuthorId.Should().Be("hc:123");

            Mocker.GetMock<ISearchForNewEntity>()
                .Verify(s => s.SearchForNewEntity("Dune", false), Times.Once());
        }

        [Test]
        public void should_return_authors_then_books_when_book_only_is_false()
        {
            var metadata = GivenAuthorMetadata();
            var author = GivenAuthor(metadata);
            var book = GivenBook(metadata);

            Mocker.GetMock<ISearchForNewEntity>()
                .Setup(s => s.SearchForNewEntity("Dune", false))
                .Returns(new List<object> { author, book });

            var results = _controller.Search("Dune", false) as List<SearchResource>;

            results.Should().NotBeNull();
            results.Should().HaveCount(2);
            results[0].Author.Should().NotBeNull();
            results[0].Author.ForeignAuthorId.Should().Be("hc:123");
            results[0].Book.Should().BeNull();
            results[1].Author.Should().BeNull();
            results[1].Book.Should().NotBeNull();
            results[1].Book.ForeignBookId.Should().Be("hc:77");
            results[1].Book.Author.Should().NotBeNull();
            results[1].Book.Author.ForeignAuthorId.Should().Be("hc:123");

            Mocker.GetMock<ISearchForNewEntity>()
                .Verify(s => s.SearchForNewEntity("Dune", false), Times.Once());
        }
    }
}
