using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Books;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MediaCover;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public partial class HardcoverProxy
    {
        private static readonly string AuthorBibliographyContributionsQuery = @"
            query GetHardcoverAuthorBibliographyContributions($authorId: Int!, $after: Int!) {
              contributions(where: {author_id: {_eq: $authorId}, contributable_type: {_eq: ""Book""}, contributable_id: {_gt: $after}}, order_by: {contributable_id: asc}, limit: " + ContributionsRowLimit + @") {" + ContributionFields + @"
              }
            }";

        private static readonly string AuthorBibliographyBooksQuery = @"
            query GetHardcoverAuthorBibliographyBooks($ids: [Int!]!) {
              books(where: {id: {_in: $ids}}, limit: " + BooksRowLimit + @") {" + BookFields + @"
              }
              editions(where: {book_id: {_in: $ids}}, limit: " + EditionsRowLimit + @") {" + EditionFields + @"
              }
            }";

        private readonly ConcurrentDictionary<int, CachedBibliography> _bibliographyCache = new ConcurrentDictionary<int, CachedBibliography>();

        public AuthorBibliography GetAuthorBibliography(string foreignAuthorId)
        {
            var authorId = ParseHardcoverAuthorId(foreignAuthorId);

            if (TryGetCachedBibliography(authorId, out var cached))
            {
                return cached;
            }

            var authorData = _client.ExecuteAsync<HardcoverAuthorList>(AuthorQuery, new { id = authorId }).GetAwaiter().GetResult();
            var authorRow = authorData?.Authors?.FirstOrDefault();

            if (authorRow == null)
            {
                _logger.Debug("Hardcover author {0} returned no row", foreignAuthorId);
                throw new AuthorNotFoundException(foreignAuthorId);
            }

            var metadata = MapAuthorMetadata(authorRow);
            var bookIds = FetchBibliographyBookIds(authorId, foreignAuthorId);
            var books = HydrateBibliographyBooks(authorId, bookIds);

            books = books
                .OrderBy(x => x.ReleaseDate.HasValue ? 0 : 1)
                .ThenBy(x => x.ReleaseDate ?? DateTime.MaxValue)
                .ThenBy(x => x.Title ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.ForeignBookId ?? string.Empty, StringComparer.Ordinal)
                .ToList();

            var bibliography = new AuthorBibliography
            {
                ForeignAuthorId = metadata.ForeignAuthorId,
                AuthorName = metadata.Name,
                Overview = metadata.Overview.IsNotNullOrWhiteSpace() ? metadata.Overview : null,
                RemotePoster = ExtractHttpImageUrl(metadata.Images, MediaCoverTypes.Poster),
                Books = books
            };

            CacheBibliography(authorId, bibliography);

            return bibliography;
        }

        private List<int> FetchBibliographyBookIds(int authorId, string foreignAuthorId)
        {
            var bookIds = new List<int>();
            var seenBookIds = new HashSet<int>();
            var after = 0;

            while (true)
            {
                var contributionsData = _client.ExecuteAsync<HardcoverContributionList>(
                    AuthorBibliographyContributionsQuery,
                    new { authorId, after }).GetAwaiter().GetResult();

                var page = contributionsData?.Contributions ?? new List<HardcoverContribution>();
                var pageMaxBookId = 0;
                var hasPositiveBookId = false;

                foreach (var contribution in page)
                {
                    if (string.Equals(contribution.ContributableType, "Book", StringComparison.OrdinalIgnoreCase) &&
                        contribution.ContributableId > 0)
                    {
                        hasPositiveBookId = true;

                        if (contribution.ContributableId > pageMaxBookId)
                        {
                            pageMaxBookId = contribution.ContributableId;
                        }

                        if (seenBookIds.Add(contribution.ContributableId))
                        {
                            bookIds.Add(contribution.ContributableId);
                        }
                    }
                }

                if (page.Count < ContributionsRowLimit)
                {
                    break;
                }

                if (!hasPositiveBookId || pageMaxBookId <= after)
                {
                    throw new HardcoverException(
                        $"Hardcover author {foreignAuthorId}: bibliography contributions pagination did not advance past contributable_id {after}.");
                }

                after = pageMaxBookId;
            }

            return bookIds;
        }

        private List<AuthorBibliographyBook> HydrateBibliographyBooks(int authorId, List<int> bookIds)
        {
            var books = new List<AuthorBibliographyBook>();

            if (!bookIds.Any())
            {
                _logger.Debug("Hardcover author {0} has no Book-typed contributions", authorId);
                return books;
            }

            var seenForeignBookIds = new HashSet<string>(StringComparer.Ordinal);

            for (var offset = 0; offset < bookIds.Count; offset += BooksRowLimit)
            {
                var count = Math.Min(BooksRowLimit, bookIds.Count - offset);
                var batch = bookIds.GetRange(offset, count);
                var detail = _client.ExecuteAsync<HardcoverDetailData>(
                    AuthorBibliographyBooksQuery,
                    new { ids = batch }).GetAwaiter().GetResult();

                var bookRows = detail?.Books ?? new List<HardcoverBookResource>();
                var editionRows = detail?.Editions ?? new List<HardcoverEditionResource>();

                WarnIfTruncated($"author {authorId}", "editions", editionRows.Count, EditionsRowLimit);

                var editionsByBook = editionRows
                    .GroupBy(x => x.BookId)
                    .ToDictionary(x => x.Key, x => x.ToList());

                foreach (var bookRow in bookRows)
                {
                    editionsByBook.TryGetValue(bookRow.Id, out var bookEditions);

                    var mappedBook = MapBook(bookRow, bookEditions);

                    if (!seenForeignBookIds.Add(mappedBook.ForeignBookId))
                    {
                        continue;
                    }

                    books.Add(MapBibliographyBook(mappedBook));
                }
            }

            return books;
        }

        private static AuthorBibliographyBook MapBibliographyBook(Book book)
        {
            var monitoredEdition = book.Editions?.Value?.FirstOrDefault(x => x.Monitored);

            return new AuthorBibliographyBook
            {
                ForeignBookId = book.ForeignBookId,
                Title = book.Title,
                ReleaseDate = book.ReleaseDate,
                RemoteCover = ExtractHttpImageUrl(monitoredEdition?.Images, MediaCoverTypes.Cover)
            };
        }

        private static string ExtractHttpImageUrl(List<MediaCover.MediaCover> images, MediaCoverTypes coverType)
        {
            if (images == null)
            {
                return null;
            }

            foreach (var image in images)
            {
                if (image?.CoverType != coverType || image.Url.IsNullOrWhiteSpace())
                {
                    continue;
                }

                if (Uri.TryCreate(image.Url, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    return image.Url;
                }
            }

            return null;
        }

        private bool TryGetCachedBibliography(int authorId, out AuthorBibliography bibliography)
        {
            bibliography = null;

            if (!_bibliographyCache.TryGetValue(authorId, out var entry))
            {
                return false;
            }

            if (entry.ExpiresUtc <= DateTime.UtcNow)
            {
                _bibliographyCache.TryRemove(new KeyValuePair<int, CachedBibliography>(authorId, entry));
                return false;
            }

            bibliography = entry.Bibliography;
            return true;
        }

        private void CacheBibliography(int authorId, AuthorBibliography bibliography)
        {
            _bibliographyCache[authorId] = new CachedBibliography
            {
                Bibliography = bibliography,
                ExpiresUtc = DateTime.UtcNow.AddMinutes(AuthorCacheMinutes)
            };
        }

        private sealed class CachedBibliography
        {
            public AuthorBibliography Bibliography { get; set; }
            public DateTime ExpiresUtc { get; set; }
        }
    }
}
