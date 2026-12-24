using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.ImportLists.Exclusions;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.MetadataSource.Hardcover;
using NzbDrone.Core.Profiles.Metadata;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.RootFolders;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.BooksTests
{
    [TestFixture]
    public class BookRequestServiceFixture : CoreTest<BookRequestService>
    {
        private static AuthorMetadata CreateAuthorMetadata(string foreignAuthorId = "hc:10", string name = "Frank Herbert")
        {
            return new AuthorMetadata
            {
                Id = 100,
                ForeignAuthorId = foreignAuthorId,
                Name = name
            };
        }

        private static Book CreateProviderBook(string foreignBookId = "hc:42", AuthorMetadata metadata = null)
        {
            var authorMetadata = metadata ?? CreateAuthorMetadata();

            return new Book
            {
                ForeignBookId = foreignBookId,
                Title = "Dune",
                Monitored = false,
                AuthorMetadata = authorMetadata,
                Editions = new List<Edition>
                {
                    new Edition
                    {
                        Id = 20,
                        ForeignEditionId = "hc:200",
                        Title = "Dune (Later)",
                        Monitored = true
                    },
                    new Edition
                    {
                        Id = 10,
                        ForeignEditionId = "hc:100",
                        Title = "Dune (First)",
                        Monitored = false
                    },
                    new Edition
                    {
                        Id = 5,
                        ForeignEditionId = "hc:100",
                        Title = "Dune (First Tie-Break By Id)",
                        Monitored = false
                    }
                }
            };
        }

        [Test]
        public void should_add_new_author_and_new_book_with_root_default_profiles_and_queue_search()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var secondaryMetadata = CreateAuthorMetadata("hc:11", "Other Contributor");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { secondaryMetadata, primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns((Author)null);

            Mocker.GetMock<IRootFolderService>()
                .Setup(x => x.All())
                .Returns(new List<RootFolder>
                {
                    new RootFolder { Id = 2, Path = "/books-second", DefaultQualityProfileId = 9, DefaultMetadataProfileId = 8 },
                    new RootFolder { Id = 1, Path = "/books-primary", DefaultQualityProfileId = 4, DefaultMetadataProfileId = 5 }
                });

            Author capturedAuthor = null;
            Mocker.GetMock<IAddAuthorService>()
                .Setup(x => x.AddAuthor(It.IsAny<Author>(), false))
                .Callback<Author, bool>((author, _) => capturedAuthor = author)
                .Returns<Author, bool>((author, _) =>
                {
                    author.Id = 7;
                    author.AuthorMetadataId = 100;
                    return author;
                });

            Book capturedBook = null;
            Mocker.GetMock<IBookService>()
                .Setup(x => x.AddBook(It.IsAny<Book>(), false))
                .Callback<Book, bool>((book, _) => capturedBook = book)
                .Returns<Book, bool>((book, _) =>
                {
                    book.Id = 55;
                    return book;
                });

            BookSearchCommand pushedCommand = null;
            Mocker.GetMock<IManageCommandQueue>()
                .Setup(x => x.Push(It.IsAny<BookSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()))
                .Callback<BookSearchCommand, CommandPriority, CommandTrigger>((cmd, _, _) => pushedCommand = cmd)
                .Returns(new CommandModel());

            var result = Subject.RequestBook("hc:42");

            result.Should().NotBeNull();
            result.ForeignBookId.Should().Be("hc:42");
            result.BookId.Should().Be(55);
            result.AuthorId.Should().Be(7);
            result.AuthorAdded.Should().BeTrue();
            result.SearchQueued.Should().BeTrue();
            result.AlreadyRequested.Should().BeFalse();

            capturedAuthor.Should().NotBeNull();
            capturedAuthor.Metadata.Value.Should().BeSameAs(primaryMetadata);
            capturedAuthor.CleanName.Should().Be("frankherbert");
            capturedAuthor.RootFolderPath.Should().Be("/books-primary");
            capturedAuthor.QualityProfileId.Should().Be(4);
            capturedAuthor.MetadataProfileId.Should().Be(5);
            capturedAuthor.Monitored.Should().BeTrue();
            capturedAuthor.MonitorNewItems.Should().Be(NewItemMonitorTypes.None);
            capturedAuthor.Tags.Should().NotBeNull();
            capturedAuthor.Tags.Should().BeEmpty();
            capturedAuthor.AddOptions.Should().NotBeNull();
            capturedAuthor.AddOptions.Monitor.Should().Be(MonitorTypes.Future);
            capturedAuthor.AddOptions.BooksToMonitor.Should().Equal("hc:42");
            capturedAuthor.AddOptions.Monitored.Should().BeFalse();
            capturedAuthor.AddOptions.SearchForMissingBooks.Should().BeFalse();

            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), false), Times.Once());
            Mocker.GetMock<IQualityProfileService>()
                .Verify(x => x.All(), Times.Never());
            Mocker.GetMock<IMetadataProfileService>()
                .Verify(x => x.All(), Times.Never());

            capturedBook.Should().NotBeNull();
            capturedBook.Monitored.Should().BeTrue();
            capturedBook.Added.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
            capturedBook.Author.Value.Id.Should().Be(7);
            capturedBook.AuthorMetadata.Value.Should().BeSameAs(primaryMetadata);
            capturedBook.AuthorMetadataId.Should().Be(100);
            capturedBook.AddOptions.Should().NotBeNull();
            capturedBook.AddOptions.AddType.Should().Be(BookAddType.Manual);
            capturedBook.ForeignEditionId.Should().Be("hc:200");
            capturedBook.Editions.Value.Where(e => e.Monitored).Should().ContainSingle(e => e.ForeignEditionId == "hc:200" && e.Id == 20 && e.ManualAdd);
            capturedBook.Editions.Value.Where(e => e.ManualAdd).Should().ContainSingle(e => e.ForeignEditionId == "hc:200" && e.Id == 20);
            capturedBook.Editions.Value.Count(e => !e.Monitored).Should().Be(2);
            capturedBook.Editions.Value.Where(e => !e.Monitored).Should().OnlyContain(e => !e.ManualAdd);

            Mocker.GetMock<IImportListExclusionService>()
                .Verify(x => x.Delete("hc:42"), Times.Once());
            Mocker.GetMock<IImportListExclusionService>()
                .Verify(x => x.Delete("hc:10"), Times.Once());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), false), Times.Once());
            Mocker.GetMock<IProvideBookInfo>()
                .Verify(x => x.GetBookInfo("hc:42"), Times.Once());

            pushedCommand.Should().NotBeNull();
            pushedCommand.BookIds.Should().Equal(55);
        }

        [Test]
        public void should_fallback_to_deterministic_edition_when_provider_marks_zero_monitored_editions()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);
            foreach (var edition in providerBook.Editions.Value)
            {
                edition.Monitored = false;
            }

            var existingAuthor = new Author
            {
                Id = 12,
                AuthorMetadataId = 100,
                Metadata = primaryMetadata,
                Monitored = true
            };

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns(existingAuthor);

            Book capturedBook = null;
            Mocker.GetMock<IBookService>()
                .Setup(x => x.AddBook(It.IsAny<Book>(), false))
                .Callback<Book, bool>((book, _) => capturedBook = book)
                .Returns<Book, bool>((book, _) =>
                {
                    book.Id = 88;
                    return book;
                });

            var result = Subject.RequestBook("hc:42");

            result.BookId.Should().Be(88);
            capturedBook.Should().NotBeNull();
            capturedBook.ForeignEditionId.Should().Be("hc:100");
            capturedBook.Editions.Value.Where(e => e.Monitored).Should().ContainSingle(e => e.ForeignEditionId == "hc:100" && e.Id == 5 && e.ManualAdd);
            capturedBook.Editions.Value.Where(e => e.ManualAdd).Should().ContainSingle(e => e.ForeignEditionId == "hc:100" && e.Id == 5);
            capturedBook.Editions.Value.Where(e => !e.Monitored).Should().OnlyContain(e => !e.ManualAdd);
        }

        [Test]
        public void should_add_new_book_for_existing_author_without_calling_add_author()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);
            var existingAuthor = new Author
            {
                Id = 12,
                AuthorMetadataId = 100,
                Metadata = primaryMetadata,
                Monitored = true
            };

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns(existingAuthor);

            Mocker.GetMock<IBookService>()
                .Setup(x => x.AddBook(It.IsAny<Book>(), false))
                .Returns<Book, bool>((book, _) =>
                {
                    book.Id = 88;
                    return book;
                });

            var result = Subject.RequestBook("hc:42");

            result.ForeignBookId.Should().Be("hc:42");
            result.BookId.Should().Be(88);
            result.AuthorId.Should().Be(12);
            result.AuthorAdded.Should().BeFalse();
            result.SearchQueued.Should().BeTrue();
            result.AlreadyRequested.Should().BeFalse();

            existingAuthor.Monitored.Should().BeTrue();

            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IRootFolderService>()
                .Verify(x => x.All(), Times.Never());
            Mocker.GetMock<IQualityProfileService>()
                .Verify(x => x.All(), Times.Never());
            Mocker.GetMock<IMetadataProfileService>()
                .Verify(x => x.All(), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), false), Times.Once());
            Mocker.GetMock<IManageCommandQueue>()
                .Verify(x => x.Push(It.Is<BookSearchCommand>(c => c.BookIds.SequenceEqual(new[] { 88 })), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Once());
        }

        [Test]
        public void should_return_already_requested_and_queue_search_for_existing_monitored_book()
        {
            var existingBook = new Book
            {
                Id = 33,
                ForeignBookId = "hc:42",
                AuthorMetadataId = 100,
                Monitored = true
            };

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns(existingBook);

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.GetAuthorByMetadataId(100))
                .Returns(new Author { Id = 19, AuthorMetadataId = 100 });

            Mocker.GetMock<IEditionService>()
                .Setup(x => x.GetEditionsByBook(33))
                .Returns(new List<Edition>
                {
                    new Edition { Id = 1, ForeignEditionId = "hc:200", Monitored = true }
                });

            var result = Subject.RequestBook("hc:42");

            result.ForeignBookId.Should().Be("hc:42");
            result.BookId.Should().Be(33);
            result.AuthorId.Should().Be(19);
            result.AuthorAdded.Should().BeFalse();
            result.SearchQueued.Should().BeTrue();
            result.AlreadyRequested.Should().BeTrue();

            Mocker.GetMock<IProvideBookInfo>()
                .Verify(x => x.GetBookInfo(It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.SetBookMonitored(It.IsAny<int>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IEditionService>()
                .Verify(x => x.SetMonitored(It.IsAny<Edition>()), Times.Never());
            Mocker.GetMock<IManageCommandQueue>()
                .Verify(x => x.Push(It.Is<BookSearchCommand>(c => c.BookIds.SequenceEqual(new[] { 33 })), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Once());
        }

        [Test]
        public void should_monitor_existing_unmonitored_book_and_deterministic_edition()
        {
            var existingBook = new Book
            {
                Id = 34,
                ForeignBookId = "hc:42",
                AuthorMetadataId = 101,
                Monitored = false,
                Author = new Author { Id = 21 }
            };

            var editionLate = new Edition { Id = 2, ForeignEditionId = "hc:300", Monitored = false };
            var editionEarlyHigherId = new Edition { Id = 9, ForeignEditionId = "hc:100", Monitored = false };
            var editionEarlyLowerId = new Edition { Id = 4, ForeignEditionId = "hc:100", Monitored = false };

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns(existingBook);

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.GetAuthorByMetadataId(101))
                .Returns((Author)null);

            Mocker.GetMock<IEditionService>()
                .Setup(x => x.GetEditionsByBook(34))
                .Returns(new List<Edition> { editionLate, editionEarlyHigherId, editionEarlyLowerId });

            var result = Subject.RequestBook("hc:42");

            result.ForeignBookId.Should().Be("hc:42");
            result.BookId.Should().Be(34);
            result.AuthorId.Should().Be(21);
            result.AuthorAdded.Should().BeFalse();
            result.SearchQueued.Should().BeTrue();
            result.AlreadyRequested.Should().BeFalse();

            Mocker.GetMock<IBookService>()
                .Verify(x => x.SetBookMonitored(34, true), Times.Once());
            Mocker.GetMock<IEditionService>()
                .Verify(x => x.SetMonitored(editionEarlyLowerId), Times.Once());
            Mocker.GetMock<IProvideBookInfo>()
                .Verify(x => x.GetBookInfo(It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IManageCommandQueue>()
                .Verify(x => x.Push(It.Is<BookSearchCommand>(c => c.BookIds.SequenceEqual(new[] { 34 })), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Once());
        }

        [Test]
        public void should_fallback_to_book_editions_when_edition_service_returns_empty()
        {
            var existingBook = new Book
            {
                Id = 35,
                ForeignBookId = "hc:42",
                AuthorMetadataId = 102,
                Monitored = true,
                Author = new Author { Id = 22 },
                Editions = new List<Edition>
                {
                    new Edition { Id = 1, ForeignEditionId = "hc:100", Monitored = true }
                }
            };

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns(existingBook);

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.GetAuthorByMetadataId(102))
                .Returns(new Author { Id = 22, AuthorMetadataId = 102 });

            Mocker.GetMock<IEditionService>()
                .Setup(x => x.GetEditionsByBook(35))
                .Returns(new List<Edition>());

            var result = Subject.RequestBook("hc:42");

            result.AlreadyRequested.Should().BeTrue();
            Mocker.GetMock<IBookService>()
                .Verify(x => x.SetBookMonitored(It.IsAny<int>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IEditionService>()
                .Verify(x => x.SetMonitored(It.IsAny<Edition>()), Times.Never());
        }

        [Test]
        public void should_be_idempotent_on_retry_when_book_now_exists()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);
            Book storedBook = null;
            Author storedAuthor = null;

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns(() => storedBook);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns(() => storedAuthor);

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.GetAuthorByMetadataId(100))
                .Returns(() => storedAuthor);

            Mocker.GetMock<IRootFolderService>()
                .Setup(x => x.All())
                .Returns(new List<RootFolder>
                {
                    new RootFolder { Id = 1, Path = "/books", DefaultQualityProfileId = 2, DefaultMetadataProfileId = 3 }
                });

            Mocker.GetMock<IAddAuthorService>()
                .Setup(x => x.AddAuthor(It.IsAny<Author>(), false))
                .Returns<Author, bool>((author, _) =>
                {
                    author.Id = 7;
                    author.AuthorMetadataId = 100;
                    storedAuthor = author;
                    return author;
                });

            Mocker.GetMock<IBookService>()
                .Setup(x => x.AddBook(It.IsAny<Book>(), false))
                .Returns<Book, bool>((book, _) =>
                {
                    book.Id = 55;
                    storedBook = book;
                    return book;
                });

            Mocker.GetMock<IEditionService>()
                .Setup(x => x.GetEditionsByBook(55))
                .Returns(() => storedBook.Editions.Value);

            var first = Subject.RequestBook("hc:42");
            var second = Subject.RequestBook("hc:42");

            first.AlreadyRequested.Should().BeFalse();
            first.AuthorAdded.Should().BeTrue();
            first.SearchQueued.Should().BeTrue();

            second.AlreadyRequested.Should().BeTrue();
            second.AuthorAdded.Should().BeFalse();
            second.SearchQueued.Should().BeTrue();
            second.BookId.Should().Be(55);
            second.AuthorId.Should().Be(7);

            Mocker.GetMock<IProvideBookInfo>()
                .Verify(x => x.GetBookInfo("hc:42"), Times.Once());
            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Once());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Once());
            Mocker.GetMock<IManageCommandQueue>()
                .Verify(x => x.Push(It.Is<BookSearchCommand>(c => c.BookIds.SequenceEqual(new[] { 55 })), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Exactly(2));
        }

        [Test]
        public void should_throw_conflict_with_zero_writes_when_root_folders_are_missing()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns((Author)null);

            Mocker.GetMock<IRootFolderService>()
                .Setup(x => x.All())
                .Returns(new List<RootFolder>());

            Assert.Throws<BookRequestConflictException>(() => Subject.RequestBook("hc:42"));

            ExceptionVerification.ExpectedWarns(1);

            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IManageCommandQueue>()
                .Verify(x => x.Push(It.IsAny<BookSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Never());
        }

        [Test]
        public void should_fallback_to_first_profiles_by_id_when_root_defaults_are_zero()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns((Author)null);

            Mocker.GetMock<IRootFolderService>()
                .Setup(x => x.All())
                .Returns(new List<RootFolder>
                {
                    new RootFolder { Id = 1, Path = "/books", DefaultQualityProfileId = 0, DefaultMetadataProfileId = 0 }
                });

            Mocker.GetMock<IQualityProfileService>()
                .Setup(x => x.All())
                .Returns(new List<QualityProfile>
                {
                    new QualityProfile { Id = 15, Name = "Second" },
                    new QualityProfile { Id = 3, Name = "First" }
                });

            Mocker.GetMock<IMetadataProfileService>()
                .Setup(x => x.All())
                .Returns(new List<MetadataProfile>
                {
                    new MetadataProfile { Id = 12, Name = "Second" },
                    new MetadataProfile { Id = 2, Name = "First" }
                });

            Author capturedAuthor = null;
            Mocker.GetMock<IAddAuthorService>()
                .Setup(x => x.AddAuthor(It.IsAny<Author>(), false))
                .Callback<Author, bool>((author, _) => capturedAuthor = author)
                .Returns<Author, bool>((author, _) =>
                {
                    author.Id = 7;
                    author.AuthorMetadataId = 100;
                    return author;
                });

            Mocker.GetMock<IBookService>()
                .Setup(x => x.AddBook(It.IsAny<Book>(), false))
                .Returns<Book, bool>((book, _) =>
                {
                    book.Id = 55;
                    return book;
                });

            Subject.RequestBook("hc:42");

            capturedAuthor.Should().NotBeNull();
            capturedAuthor.QualityProfileId.Should().Be(3);
            capturedAuthor.MetadataProfileId.Should().Be(2);
        }

        [Test]
        public void should_throw_conflict_with_zero_writes_when_quality_profiles_are_missing()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns((Author)null);

            Mocker.GetMock<IRootFolderService>()
                .Setup(x => x.All())
                .Returns(new List<RootFolder>
                {
                    new RootFolder { Id = 1, Path = "/books", DefaultQualityProfileId = 0, DefaultMetadataProfileId = 2 }
                });

            Mocker.GetMock<IQualityProfileService>()
                .Setup(x => x.All())
                .Returns(new List<QualityProfile>());

            Assert.Throws<BookRequestConflictException>(() => Subject.RequestBook("hc:42"));

            ExceptionVerification.ExpectedWarns(1);

            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Never());
        }

        [Test]
        public void should_throw_conflict_with_zero_writes_when_metadata_profiles_are_missing()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns((Author)null);

            Mocker.GetMock<IRootFolderService>()
                .Setup(x => x.All())
                .Returns(new List<RootFolder>
                {
                    new RootFolder { Id = 1, Path = "/books", DefaultQualityProfileId = 2, DefaultMetadataProfileId = 0 }
                });

            Mocker.GetMock<IMetadataProfileService>()
                .Setup(x => x.All())
                .Returns(new List<MetadataProfile>());

            Assert.Throws<BookRequestConflictException>(() => Subject.RequestBook("hc:42"));

            ExceptionVerification.ExpectedWarns(1);

            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Never());
        }

        [Test]
        public void should_propagate_book_not_found_from_provider()
        {
            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:999"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:999"))
                .Throws(new BookNotFoundException("hc:999"));

            Assert.Throws<BookNotFoundException>(() => Subject.RequestBook("hc:999"));

            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Never());
        }

        [Test]
        public void should_propagate_rate_limited_hardcover_exception_from_provider()
        {
            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Throws(HardcoverException.RateLimited("Rate limited", 429));

            var ex = Assert.Throws<HardcoverException>(() => Subject.RequestBook("hc:42"));

            ex.IsRateLimited.Should().BeTrue();

            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Never());
        }

        [Test]
        public void should_throw_bad_gateway_when_provider_returns_incomplete_payload()
        {
            var providerBook = CreateProviderBook("hc:42");

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:999", providerBook, new List<AuthorMetadata> { CreateAuthorMetadata("hc:10") }));

            Assert.Throws<BookRequestBadGatewayException>(() => Subject.RequestBook("hc:42"));

            ExceptionVerification.ExpectedWarns(1);

            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Never());
        }

        [Test]
        public void should_throw_bad_gateway_when_command_queue_push_fails()
        {
            var existingBook = new Book
            {
                Id = 33,
                ForeignBookId = "hc:42",
                AuthorMetadataId = 100,
                Monitored = true
            };

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns(existingBook);

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.GetAuthorByMetadataId(100))
                .Returns(new Author { Id = 19, AuthorMetadataId = 100 });

            Mocker.GetMock<IEditionService>()
                .Setup(x => x.GetEditionsByBook(33))
                .Returns(new List<Edition>
                {
                    new Edition { Id = 1, ForeignEditionId = "hc:200", Monitored = true }
                });

            Mocker.GetMock<IManageCommandQueue>()
                .Setup(x => x.Push(It.IsAny<BookSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()))
                .Throws(new InvalidOperationException("Queue storage failure"));

            Assert.Throws<BookRequestBadGatewayException>(() => Subject.RequestBook("hc:42"));

            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_throw_author_not_found_when_add_author_throws_not_found_validation_exception()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns((Author)null);

            Mocker.GetMock<IRootFolderService>()
                .Setup(x => x.All())
                .Returns(new List<RootFolder>
                {
                    new RootFolder { Id = 1, Path = "/books", DefaultQualityProfileId = 2, DefaultMetadataProfileId = 3 }
                });

            Mocker.GetMock<IAddAuthorService>()
                .Setup(x => x.AddAuthor(It.IsAny<Author>(), false))
                .Throws(new ValidationException(new List<ValidationFailure>
                {
                    new ValidationFailure("ForeignAuthorId", "An author with this ID was not found", "hc:10")
                }));

            var ex = Assert.Throws<AuthorNotFoundException>(() => Subject.RequestBook("hc:42"));

            ex.ForeignAuthorId.Should().Be("hc:10");

            Mocker.GetMock<IImportListExclusionService>()
                .Verify(x => x.Delete(It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IManageCommandQueue>()
                .Verify(x => x.Push(It.IsAny<BookSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Never());
        }

        [Test]
        public void should_throw_bad_gateway_when_new_book_queue_push_fails_and_succeed_idempotently_on_retry()
        {
            var primaryMetadata = CreateAuthorMetadata("hc:10", "Frank Herbert");
            var providerBook = CreateProviderBook("hc:42", primaryMetadata);
            Book storedBook = null;
            Author storedAuthor = null;

            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns(() => storedBook);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Returns(Tuple.Create("hc:10", providerBook, new List<AuthorMetadata> { primaryMetadata }));

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.FindById("hc:10"))
                .Returns(() => storedAuthor);

            Mocker.GetMock<IAuthorService>()
                .Setup(x => x.GetAuthorByMetadataId(100))
                .Returns(() => storedAuthor);

            Mocker.GetMock<IRootFolderService>()
                .Setup(x => x.All())
                .Returns(new List<RootFolder>
                {
                    new RootFolder { Id = 1, Path = "/books", DefaultQualityProfileId = 2, DefaultMetadataProfileId = 3 }
                });

            Mocker.GetMock<IAddAuthorService>()
                .Setup(x => x.AddAuthor(It.IsAny<Author>(), false))
                .Returns<Author, bool>((author, _) =>
                {
                    author.Id = 7;
                    author.AuthorMetadataId = 100;
                    storedAuthor = author;
                    return author;
                });

            Mocker.GetMock<IBookService>()
                .Setup(x => x.AddBook(It.IsAny<Book>(), false))
                .Returns<Book, bool>((book, _) =>
                {
                    book.Id = 55;
                    storedBook = book;
                    return book;
                });

            Mocker.GetMock<IEditionService>()
                .Setup(x => x.GetEditionsByBook(55))
                .Returns(() => storedBook.Editions.Value);

            Mocker.GetMock<IManageCommandQueue>()
                .SetupSequence(x => x.Push(It.IsAny<BookSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()))
                .Throws(new InvalidOperationException("Queue storage failure"))
                .Returns(new CommandModel());

            Assert.Throws<BookRequestBadGatewayException>(() => Subject.RequestBook("hc:42"));

            storedBook.Should().NotBeNull();
            storedBook.Monitored.Should().BeTrue();
            storedBook.Editions.Value.Should().ContainSingle(e => e.Monitored);

            var retryResult = Subject.RequestBook("hc:42");

            retryResult.Should().NotBeNull();
            retryResult.ForeignBookId.Should().Be("hc:42");
            retryResult.BookId.Should().Be(55);
            retryResult.AuthorId.Should().Be(7);
            retryResult.AuthorAdded.Should().BeFalse();
            retryResult.SearchQueued.Should().BeTrue();
            retryResult.AlreadyRequested.Should().BeTrue();

            ExceptionVerification.ExpectedWarns(1);

            Mocker.GetMock<IProvideBookInfo>()
                .Verify(x => x.GetBookInfo("hc:42"), Times.Once());
            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Once());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Once());
            Mocker.GetMock<IManageCommandQueue>()
                .Verify(x => x.Push(It.Is<BookSearchCommand>(c => c.BookIds.SequenceEqual(new[] { 55 })), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Exactly(2));
        }

        [Test]
        public void should_throw_bad_gateway_when_provider_throws_generic_exception()
        {
            Mocker.GetMock<IBookService>()
                .Setup(x => x.FindById("hc:42"))
                .Returns((Book)null);

            Mocker.GetMock<IProvideBookInfo>()
                .Setup(x => x.GetBookInfo("hc:42"))
                .Throws(new InvalidOperationException("Bearer secret-hardcover-api-token-xyz failed"));

            var ex = Assert.Throws<BookRequestBadGatewayException>(() => Subject.RequestBook("hc:42"));

            ex.Message.Should().NotContain("secret-hardcover-api-token-xyz");

            ExceptionVerification.ExpectedWarns(1);

            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IImportListExclusionService>()
                .Verify(x => x.Delete(It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IBookService>()
                .Verify(x => x.AddBook(It.IsAny<Book>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IManageCommandQueue>()
                .Verify(x => x.Push(It.IsAny<BookSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Never());
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("123")]
        [TestCase("gr:123")]
        [TestCase("hc:")]
        [TestCase("hc:0")]
        [TestCase("hc:001")]
        [TestCase("hc:-1")]
        [TestCase("hc:+1")]
        [TestCase(" hc:1")]
        [TestCase("hc:1 ")]
        [TestCase("hc:1\n")]
        [TestCase("hc:2147483648")]
        public void should_throw_validation_exception_with_zero_dependency_calls_for_invalid_foreign_book_id(string invalidId)
        {
            Assert.Throws<BookRequestValidationException>(() => Subject.RequestBook(invalidId));

            Mocker.GetMock<IBookService>()
                .Verify(x => x.FindById(It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IProvideBookInfo>()
                .Verify(x => x.GetBookInfo(It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IAuthorService>()
                .Verify(x => x.FindById(It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IAuthorService>()
                .Verify(x => x.GetAuthorByMetadataId(It.IsAny<int>()), Times.Never());
            Mocker.GetMock<IEditionService>()
                .Verify(x => x.GetEditionsByBook(It.IsAny<int>()), Times.Never());
            Mocker.GetMock<IAddAuthorService>()
                .Verify(x => x.AddAuthor(It.IsAny<Author>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IRootFolderService>()
                .Verify(x => x.All(), Times.Never());
            Mocker.GetMock<IQualityProfileService>()
                .Verify(x => x.All(), Times.Never());
            Mocker.GetMock<IMetadataProfileService>()
                .Verify(x => x.All(), Times.Never());
            Mocker.GetMock<IImportListExclusionService>()
                .Verify(x => x.Delete(It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IManageCommandQueue>()
                .Verify(x => x.Push(It.IsAny<BookSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Never());
        }
    }
}
