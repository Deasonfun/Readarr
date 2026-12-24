using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using FluentValidation;
using NLog;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.ImportLists.Exclusions;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.MetadataSource.Hardcover;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Profiles.Metadata;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.RootFolders;

namespace NzbDrone.Core.Books
{
    public interface IBookRequestService
    {
        BookRequestResult RequestBook(string foreignBookId);
    }

    public class BookRequestResult
    {
        public string ForeignBookId { get; set; }
        public int BookId { get; set; }
        public int AuthorId { get; set; }
        public bool AuthorAdded { get; set; }
        public bool SearchQueued { get; set; }
        public bool AlreadyRequested { get; set; }
    }

    public class BookRequestService : IBookRequestService
    {
        private static readonly Regex ForeignBookIdRegex = new Regex(@"\Ahc:[1-9][0-9]*\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly IBookService _bookService;
        private readonly IAuthorService _authorService;
        private readonly IEditionService _editionService;
        private readonly IAddAuthorService _addAuthorService;
        private readonly IProvideBookInfo _bookInfo;
        private readonly IRootFolderService _rootFolderService;
        private readonly IQualityProfileService _qualityProfileService;
        private readonly IMetadataProfileService _metadataProfileService;
        private readonly IImportListExclusionService _importListExclusionService;
        private readonly IManageCommandQueue _commandQueueManager;
        private readonly Logger _logger;

        public BookRequestService(
            IBookService bookService,
            IAuthorService authorService,
            IEditionService editionService,
            IAddAuthorService addAuthorService,
            IProvideBookInfo bookInfo,
            IRootFolderService rootFolderService,
            IQualityProfileService qualityProfileService,
            IMetadataProfileService metadataProfileService,
            IImportListExclusionService importListExclusionService,
            IManageCommandQueue commandQueueManager,
            Logger logger)
        {
            _bookService = bookService;
            _authorService = authorService;
            _editionService = editionService;
            _addAuthorService = addAuthorService;
            _bookInfo = bookInfo;
            _rootFolderService = rootFolderService;
            _qualityProfileService = qualityProfileService;
            _metadataProfileService = metadataProfileService;
            _importListExclusionService = importListExclusionService;
            _commandQueueManager = commandQueueManager;
            _logger = logger;
        }

        public static bool IsValidForeignBookId(string foreignBookId)
        {
            if (string.IsNullOrEmpty(foreignBookId) || !ForeignBookIdRegex.IsMatch(foreignBookId))
            {
                return false;
            }

            return int.TryParse(foreignBookId.Substring(3), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0;
        }

        public BookRequestResult RequestBook(string foreignBookId)
        {
            if (!IsValidForeignBookId(foreignBookId))
            {
                throw new BookRequestValidationException("foreignBookId must be a valid Hardcover book id in the form hc:<positive integer>.");
            }

            var existingBook = _bookService.FindById(foreignBookId);
            if (existingBook != null)
            {
                return RequestExistingBook(foreignBookId, existingBook);
            }

            return RequestNewBook(foreignBookId);
        }

        private BookRequestResult RequestExistingBook(string foreignBookId, Book existingBook)
        {
            _logger.Debug("Book {0} already exists with id {1}; ensuring monitoring and queuing search", foreignBookId, existingBook.Id);

            var author = _authorService.GetAuthorByMetadataId(existingBook.AuthorMetadataId);
            var authorId = author?.Id ?? existingBook.AuthorId;

            var editions = _editionService.GetEditionsByBook(existingBook.Id);
            if (editions == null || !editions.Any())
            {
                editions = existingBook.Editions?.Value;
            }

            var hasMonitoredEdition = editions != null && editions.Any(x => x.Monitored);
            var alreadyMonitored = existingBook.Monitored && hasMonitoredEdition;

            if (!existingBook.Monitored)
            {
                _bookService.SetBookMonitored(existingBook.Id, true);
            }

            if (!hasMonitoredEdition && editions != null && editions.Any())
            {
                var selectedEdition = SelectDeterministicEdition(editions);
                _editionService.SetMonitored(selectedEdition);
            }

            QueueBookSearch(existingBook.Id, foreignBookId);

            return new BookRequestResult
            {
                ForeignBookId = foreignBookId,
                BookId = existingBook.Id,
                AuthorId = authorId,
                AuthorAdded = false,
                SearchQueued = true,
                AlreadyRequested = alreadyMonitored
            };
        }

        private BookRequestResult RequestNewBook(string foreignBookId)
        {
            var bookInfo = FetchBookInfo(foreignBookId);

            if (bookInfo == null ||
                string.IsNullOrWhiteSpace(bookInfo.Item1) ||
                bookInfo.Item2 == null ||
                bookInfo.Item2.Editions?.Value == null ||
                !bookInfo.Item2.Editions.Value.Any() ||
                bookInfo.Item3 == null)
            {
                _logger.Warn("Metadata provider returned incomplete book info for {0}", foreignBookId);
                throw new BookRequestBadGatewayException($"Metadata provider returned incomplete book info for '{foreignBookId}'.");
            }

            var foreignAuthorId = bookInfo.Item1;
            var providerBook = bookInfo.Item2;
            var primaryMetadata = bookInfo.Item3.FirstOrDefault(x => x != null && string.Equals(x.ForeignAuthorId, foreignAuthorId, StringComparison.Ordinal));

            if (primaryMetadata == null)
            {
                _logger.Warn("Metadata provider returned no primary author metadata matching {0} for book {1}", foreignAuthorId, foreignBookId);
                throw new BookRequestBadGatewayException($"Metadata provider returned no primary author metadata for '{foreignBookId}'.");
            }

            var dbAuthor = _authorService.FindById(foreignAuthorId);
            var authorAdded = false;

            if (dbAuthor == null)
            {
                var newAuthor = BuildNewAuthor(foreignBookId, primaryMetadata);
                dbAuthor = AddAuthor(foreignBookId, foreignAuthorId, newAuthor);
                authorAdded = true;
            }

            var editions = providerBook.Editions.Value;
            var selectedEdition = SelectNewBookEdition(editions);

            foreach (var edition in editions)
            {
                var isSelected = ReferenceEquals(edition, selectedEdition);
                edition.Monitored = isSelected;
                edition.ManualAdd = isSelected;
            }

            providerBook.Monitored = true;
            providerBook.Added = DateTime.UtcNow;
            providerBook.Author = dbAuthor;
            providerBook.AuthorMetadata = primaryMetadata;
            providerBook.AuthorMetadataId = dbAuthor.AuthorMetadataId;
            providerBook.ForeignEditionId = selectedEdition.ForeignEditionId;
            providerBook.AddOptions = new AddBookOptions
            {
                AddType = BookAddType.Manual
            };

            var addedBook = AddBook(foreignBookId, foreignAuthorId, providerBook);
            var bookId = addedBook.Id;
            var authorId = addedBook.AuthorId != 0 ? addedBook.AuthorId : dbAuthor.Id;

            QueueBookSearch(bookId, foreignBookId);

            return new BookRequestResult
            {
                ForeignBookId = foreignBookId,
                BookId = bookId,
                AuthorId = authorId,
                AuthorAdded = authorAdded,
                SearchQueued = true,
                AlreadyRequested = false
            };
        }

        private Tuple<string, Book, List<AuthorMetadata>> FetchBookInfo(string foreignBookId)
        {
            try
            {
                return _bookInfo.GetBookInfo(foreignBookId);
            }
            catch (BookNotFoundException)
            {
                throw;
            }
            catch (AuthorNotFoundException)
            {
                throw;
            }
            catch (HardcoverException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Metadata lookup failed for book {0}", foreignBookId);
                throw new BookRequestBadGatewayException($"Failed to fetch metadata for book '{foreignBookId}'.", ex);
            }
        }

        private Author BuildNewAuthor(string foreignBookId, AuthorMetadata primaryMetadata)
        {
            var rootFolders = _rootFolderService.All();
            if (rootFolders == null || !rootFolders.Any())
            {
                _logger.Warn("Cannot request book {0}: no root folders configured", foreignBookId);
                throw new BookRequestConflictException("No root folders are configured.");
            }

            var rootFolder = rootFolders.OrderBy(x => x.Id).First();

            var qualityProfileId = rootFolder.DefaultQualityProfileId;
            if (qualityProfileId == 0)
            {
                var qualityProfiles = _qualityProfileService.All();
                if (qualityProfiles == null || !qualityProfiles.Any())
                {
                    _logger.Warn("Cannot request book {0}: no quality profiles configured", foreignBookId);
                    throw new BookRequestConflictException("No quality profiles are configured.");
                }

                qualityProfileId = qualityProfiles.OrderBy(x => x.Id).First().Id;
            }

            var metadataProfileId = rootFolder.DefaultMetadataProfileId;
            if (metadataProfileId == 0)
            {
                var metadataProfiles = _metadataProfileService.All();
                if (metadataProfiles == null || !metadataProfiles.Any())
                {
                    _logger.Warn("Cannot request book {0}: no metadata profiles configured", foreignBookId);
                    throw new BookRequestConflictException("No metadata profiles are configured.");
                }

                metadataProfileId = metadataProfiles.OrderBy(x => x.Id).First().Id;
            }

            return new Author
            {
                Metadata = primaryMetadata,
                CleanName = primaryMetadata.Name.CleanAuthorName(),
                RootFolderPath = rootFolder.Path,
                QualityProfileId = qualityProfileId,
                MetadataProfileId = metadataProfileId,
                Monitored = true,
                MonitorNewItems = NewItemMonitorTypes.None,
                Tags = new HashSet<int>(),
                AddOptions = new AddAuthorOptions
                {
                    Monitor = MonitorTypes.Future,
                    BooksToMonitor = new List<string> { foreignBookId },
                    Monitored = false,
                    SearchForMissingBooks = false
                }
            };
        }

        private Author AddAuthor(string foreignBookId, string foreignAuthorId, Author author)
        {
            try
            {
                var addedAuthor = _addAuthorService.AddAuthor(author, false);
                if (addedAuthor == null)
                {
                    _logger.Warn("AddAuthorService returned null for author {0} (book {1})", foreignAuthorId, foreignBookId);
                    throw new BookRequestBadGatewayException($"Failed to add author '{foreignAuthorId}' for book '{foreignBookId}'.");
                }

                return addedAuthor;
            }
            catch (BookRequestBadGatewayException)
            {
                throw;
            }
            catch (BookNotFoundException)
            {
                throw;
            }
            catch (AuthorNotFoundException)
            {
                throw;
            }
            catch (HardcoverException)
            {
                throw;
            }
            catch (ValidationException ex) when (IsAuthorNotFoundValidationException(ex))
            {
                throw new AuthorNotFoundException(foreignAuthorId);
            }
            catch (Exception ex)
            {
                if (IsAuthorNotFoundValidationException(ex))
                {
                    throw new AuthorNotFoundException(foreignAuthorId);
                }

                _logger.Warn(ex, "Failed to add author {0} for book {1}", foreignAuthorId, foreignBookId);
                throw new BookRequestBadGatewayException($"Failed to add author '{foreignAuthorId}' for book '{foreignBookId}'.", ex);
            }
        }

        private Book AddBook(string foreignBookId, string foreignAuthorId, Book book)
        {
            try
            {
                _importListExclusionService.Delete(book.ForeignBookId);
                _importListExclusionService.Delete(foreignAuthorId);

                var addedBook = _bookService.AddBook(book, false);
                if (addedBook == null)
                {
                    _logger.Warn("BookService.AddBook returned null for book {0}", foreignBookId);
                    throw new BookRequestBadGatewayException($"Failed to add book '{foreignBookId}'.");
                }

                return addedBook;
            }
            catch (BookRequestBadGatewayException)
            {
                throw;
            }
            catch (BookNotFoundException)
            {
                throw;
            }
            catch (AuthorNotFoundException)
            {
                throw;
            }
            catch (HardcoverException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Failed to add book {0}", foreignBookId);
                throw new BookRequestBadGatewayException($"Failed to add book '{foreignBookId}'.", ex);
            }
        }

        private void QueueBookSearch(int bookId, string foreignBookId)
        {
            try
            {
                _commandQueueManager.Push(new BookSearchCommand(new List<int> { bookId }));
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Failed to queue search command for book {0} (id {1})", foreignBookId, bookId);
                throw new BookRequestBadGatewayException($"Failed to queue search for book '{foreignBookId}'.", ex);
            }
        }

        private static bool IsAuthorNotFoundValidationException(Exception ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                if (current is ValidationException validationException &&
                    validationException.Errors != null &&
                    validationException.Errors.Any(error =>
                        error != null &&
                        string.Equals(error.PropertyName, "ForeignAuthorId", StringComparison.OrdinalIgnoreCase) &&
                        error.ErrorMessage != null &&
                        error.ErrorMessage.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return true;
                }
            }

            return false;
        }

        private static Edition SelectNewBookEdition(IEnumerable<Edition> editions)
        {
            var editionList = editions.ToList();
            var monitoredEditions = editionList.Where(x => x.Monitored).ToList();

            if (monitoredEditions.Count == 1)
            {
                return monitoredEditions[0];
            }

            return SelectDeterministicEdition(editionList);
        }

        private static Edition SelectDeterministicEdition(IEnumerable<Edition> editions)
        {
            return editions
                .OrderBy(x => x.ForeignEditionId, StringComparer.Ordinal)
                .ThenBy(x => x.Id)
                .First();
        }
    }
}
