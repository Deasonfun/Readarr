using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Books;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MediaCover;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public partial class HardcoverProxy : IProvideAuthorInfo, IProvideBookInfo, ISearchForNewBook, ISearchForNewAuthor, ISearchForNewEntity
    {
        private const string IdPrefix = "hc:";

        // Author row cache lifetime, so repeated contributor lookups inside one refresh cycle
        // do not re-fetch author rows.
        private const int AuthorCacheMinutes = 10;

        // Row cap of the batched AuthorsQuery below; GetBookInfo warns when a result reaches
        // it because contributor attribution may then be incomplete.
        private const int AuthorBatchRowLimit = 100;

        // Per-root row caps, copied from Hardcover's documented per-query caps. A larger `limit`
        // is silently cut to the cap without an error, so the truncation guard must compare
        // against the cap actually applied, not a single shared constant: books 1,000,
        // editions 5,000, contributions 100, book_series 997, authors 100.
        private const int BooksRowLimit = 1000;
        private const int EditionsRowLimit = 5000;
        private const int BookSeriesRowLimit = 997;
        private const int ContributionsRowLimit = 100;

        // Selection sets shared by the single-book and batched author queries below. The book
        // and edition selections keep the pinned schema fields the ticket lists (the Readarr
        // Book model has no matching members for several of them yet); the author selection is
        // trimmed to the fields MapAuthorMetadata actually maps.
        private const string BookFields = @"
                id
                title
                subtitle
                description
                slug
                pages
                release_date
                release_year
                rating
                ratings_count
                users_count
                image_id
                image { url }
                canonical_id
                compilation
                default_ebook_edition_id
                default_audio_edition_id
                default_cover_edition_id
                editions_count";

        private const string EditionFields = @"
                id
                book_id
                title
                subtitle
                isbn_10
                isbn_13
                asin
                pages
                release_date
                release_year
                publisher { name }
                language { code2 code3 language }
                image { url }
                edition_format
                physical_format
                reading_format_id
                canonical_id
                object_type
                users_count";

        private const string BookSeriesFields = @"
                book_id
                series_id
                position
                series {
                  id
                  name
                  description
                  books_count
                  is_completed
                  author_id
                }";

        // Review-003 (critical): the pinned SDL's contributions type has no book_id column -- the
        // author/book link is polymorphic: contributable_id (the target's id) plus
        // contributable_type (the target kind, "Book" or "Edition"). primary_override is the only
        // role signal upstream exposes and drives ResolvePrimaryAuthorId below.
        private const string ContributionFields = @"
                author_id
                contributable_id
                contributable_type
                primary_override";

        private const string AuthorFields = @"
                id
                name
                name_personal
                bio
                image { url }
                born_date
                death_date";

        // Shared with HardcoverConnectionTester: one capped author row is the cheapest query
        // that proves the token works and returns a real GraphQL payload.
        public const string AuthorQuery = @"
            query GetHardcoverAuthor($id: Int!) {
              authors(where: {id: {_eq: $id}}, limit: 1) {" + AuthorFields + @"
              }
            }";

        private const string AuthorsQuery = @"
            query GetHardcoverAuthors($ids: [Int!]!) {
              authors(where: {id: {_in: $ids}}, limit: 100) {" + AuthorFields + @"
              }
            }";

        private static readonly string AuthorContributionsQuery = @"
            query GetHardcoverAuthorContributions($authorId: Int!) {
              contributions(where: {author_id: {_eq: $authorId}, contributable_type: {_eq: ""Book""}}, order_by: {contributable_id: asc}, limit: " + ContributionsRowLimit + @") {" + ContributionFields + @"
              }
            }";

        // One multi-root query per book: book row, editions, series rows and contributions in a
        // single round trip, instead of four sequential queries per book.
        private static readonly string BookDetailQuery = @"
            query GetHardcoverBookDetail($id: Int!) {
              books(where: {id: {_eq: $id}}, limit: 1) {" + BookFields + @"
              }
              editions(where: {book_id: {_eq: $id}}, limit: " + EditionsRowLimit + @") {" + EditionFields + @"
              }
              book_series(where: {book_id: {_eq: $id}}, order_by: {book_id: asc}, limit: " + BookSeriesRowLimit + @") {" + BookSeriesFields + @"
              }
              contributions(where: {contributable_id: {_eq: $id}, contributable_type: {_eq: ""Book""}}, order_by: {contributable_id: asc}, limit: " + ContributionsRowLimit + @") {" + ContributionFields + @"
              }
            }";

        // One multi-root query per author refresh: every book the author contributed to, with
        // all editions and series rows batched via _in, instead of three queries per book.
        private static readonly string AuthorBooksQuery = @"
            query GetHardcoverAuthorBooks($ids: [Int!]!) {
              books(where: {id: {_in: $ids}}, limit: " + BooksRowLimit + @") {" + BookFields + @"
              }
              editions(where: {book_id: {_in: $ids}}, limit: " + EditionsRowLimit + @") {" + EditionFields + @"
              }
              book_series(where: {book_id: {_in: $ids}}, order_by: {book_id: asc}, limit: " + BookSeriesRowLimit + @") {" + BookSeriesFields + @"
              }
            }";

        private readonly IHardcoverClient _client;
        private readonly Logger _logger;
        private readonly ConcurrentDictionary<int, CachedAuthorRow> _authorCache = new ConcurrentDictionary<int, CachedAuthorRow>();

        public HardcoverProxy(IHardcoverClient client)
        {
            _client = client;
            _logger = LogManager.GetCurrentClassLogger();
        }

        // Review-002 (low): useCache gates only the author-row fetch below; the contributions
        // and batched book queries in MapAuthorBooks always run.
        public Author GetAuthorInfo(string readarrId, bool useCache = true)
        {
            var authorId = ParseHardcoverAuthorId(readarrId);

            var row = GetAuthorRow(authorId, useCache);

            if (row == null)
            {
                _logger.Debug("Hardcover author {0} returned no row", readarrId);
                throw new AuthorNotFoundException(readarrId);
            }

            var metadata = MapAuthorMetadata(row);

            var author = new Author
            {
                Metadata = metadata,
                CleanName = Parser.Parser.CleanAuthorName(metadata.Name)
            };

            MapAuthorBooks(author, metadata, authorId);

            return author;
        }

        public HashSet<string> GetChangedAuthors(DateTime startTime)
        {
            // Hardcover exposes no changed-authors feed; a full catalog crawl is deliberately not attempted.
            _logger.Debug("Hardcover does not expose a changed-authors feed; returning no changed authors since {0}", startTime);
            return new HashSet<string>();
        }

        public Tuple<string, Book, List<AuthorMetadata>> GetBookInfo(string id)
        {
            var bookId = ParseHardcoverBookId(id);

            var detail = _client.ExecuteAsync<HardcoverDetailData>(BookDetailQuery, new { id = bookId }).GetAwaiter().GetResult();
            var bookRow = detail?.Books?.FirstOrDefault();

            if (bookRow == null)
            {
                _logger.Debug("Hardcover book {0} returned no row", id);
                throw new BookNotFoundException(id);
            }

            // Review-003 (medium): every consumer dereferences Editions.Value.Single(x => x.Monitored),
            // so a book whose editions root returns no rows cannot be represented safely. Fail the
            // same way the discovery path does (H-077) instead of persisting an edition-less book
            // that later throws "Sequence contains no elements" during cover refresh.
            // Review-001 (info): checked here, before the contributor round-trip -- editions arrive
            // in this same detail response, so an edition-less book costs no second query.
            if (detail?.Editions == null || !detail.Editions.Any())
            {
                _logger.Debug("Hardcover book {0} returned no editions; cannot represent it safely", id);
                throw new BookNotFoundException(id);
            }

            WarnIfTruncated($"book {id}", "editions", detail?.Editions?.Count ?? 0, EditionsRowLimit);
            WarnIfTruncated($"book {id}", "book_series", detail?.BookSeries?.Count ?? 0, BookSeriesRowLimit);

            var contributions = detail?.Contributions ?? new List<HardcoverContribution>();
            WarnIfTruncated($"book {id}", "contributions", contributions.Count, ContributionsRowLimit);

            var authorIds = contributions.Select(x => x.AuthorId).Where(x => x > 0).Distinct().ToList();

            if (!authorIds.Any())
            {
                // Item1 is the primary contributor's foreign author id and Item3 the contributor
                // metadata; RefreshBookService passes Item1 to GetAuthorInfo and AddBookService
                // matches Item3 on Item1, so a book with no contributions cannot satisfy the
                // contract, and both callers handle BookNotFoundException.
                _logger.Debug("Hardcover book {0} has no recorded contributions; cannot attribute an author", id);
                throw new BookNotFoundException(id);
            }

            var authorRows = GetAuthorRows(authorIds);

            if (authorRows.Count >= AuthorBatchRowLimit)
            {
                _logger.Warn("Hardcover book {0}: contributor author query returned {1} rows (batch limit); some contributors may be unattributed", id, authorRows.Count);
            }

            var authorMetadata = authorRows.Select(MapAuthorMetadata).ToList();

            if (authorMetadata.Count == 0)
            {
                // Review-002 (low): deleted/merged upstream authors or ids beyond the batch
                // limit leave no author row. Item1/Item3 need an author, and both callers
                // handle BookNotFoundException; an InvalidOperationException here would not.
                _logger.Debug("Hardcover book {0}: no contributor returned an author row; cannot attribute an author", id);
                throw new BookNotFoundException(id);
            }

            var primaryAuthorId = ResolvePrimaryAuthorId(contributions);
            var primary = authorMetadata.FirstOrDefault(x => x.ForeignAuthorId == $"hc:{primaryAuthorId}");

            if (primary == null)
            {
                _logger.Debug("Hardcover book {0}: primary contributor hc:{1} returned no author row", id, primaryAuthorId);
                primary = authorMetadata.FirstOrDefault();
            }

            // Review-002 (medium): Item1 must name the author row actually returned in Item3.
            // Emitting the primary contributor id while Item3 held a substitute made
            // RefreshBookService call GetAuthorInfo for an id with no row (AuthorNotFoundException,
            // which its BookNotFoundException handler does not catch) and made AddBookService
            // match AuthorMetadata to null.
            var resolvedPrimaryAuthorId = ParseHardcoverAuthorId(primary.ForeignAuthorId);

            if (resolvedPrimaryAuthorId != primaryAuthorId)
            {
                _logger.Debug("Hardcover book {0}: primary contributor hc:{1} has no author row; attributing to hc:{2}", id, primaryAuthorId, resolvedPrimaryAuthorId);
            }

            var book = MapBook(bookRow, detail?.Editions);

            MapSeriesLinks(detail?.BookSeries ?? new List<HardcoverBookSeriesResource>(), new Dictionary<int, Book> { { bookId, book } }, resolvedPrimaryAuthorId);

            // Direct consumers dereference book.AuthorMetadata (ImportListSyncService,
            // RefreshBookService); reuse the Item3 instance so ForeignAuthorId comparisons hold.
            book.AuthorMetadata = primary;
            book.Author = new Author { Metadata = primary, CleanName = Parser.Parser.CleanAuthorName(primary.Name) };

            return Tuple.Create(primary.ForeignAuthorId, book, authorMetadata);
        }

        private int ParseHardcoverAuthorId(string readarrId)
        {
            if (readarrId.IsNotNullOrWhiteSpace() && readarrId.StartsWith(IdPrefix) &&
                int.TryParse(readarrId.Substring(IdPrefix.Length), out var authorId))
            {
                return authorId;
            }

            _logger.Debug("Hardcover author id {0} is not a Hardcover id; treating it as a legacy Goodreads id", readarrId);
            throw new AuthorNotFoundException(readarrId);
        }

        private int ParseHardcoverBookId(string readarrId)
        {
            if (readarrId.IsNotNullOrWhiteSpace() && readarrId.StartsWith(IdPrefix) &&
                int.TryParse(readarrId.Substring(IdPrefix.Length), out var bookId))
            {
                return bookId;
            }

            _logger.Debug("Hardcover book id {0} is not a Hardcover id; treating it as a legacy Goodreads id", readarrId);
            throw new BookNotFoundException(readarrId);
        }

        // Review-003 (low): Books.TitleSlug, Editions.TitleSlug and AuthorMetadata slugs carry
        // unique indexes, and the retired BookInfo proxy seeded them with a bare foreign id.
        // Hardcover ids are small integers that can equal a Goodreads numeric id in a mixed-source
        // library, so slugs are namespaced "hc-{id}" -- a deliberate deviation from the reference.
        private static string NamespacedSlug(int id) => $"hc-{id}";

        // Review-003 (info): warn when a capped query returns exactly the cap, mirroring the
        // AuthorBatchRowLimit guard; rows past the cap are dropped, never guessed.
        private void WarnIfTruncated(string context, string root, int count, int limit)
        {
            if (count >= limit)
            {
                _logger.Warn("Hardcover {0}: {1} query returned {2} rows (row limit {3}); results may be truncated", context, root, count, limit);
            }
        }

        // Author.Books and Author.Series must always be non-null collections: RefreshAuthorService
        // reaches MetadataProfileService.FilterBooks, which dereferences input.Series.Value and
        // input.Books.Value on every author refresh.
        private void MapAuthorBooks(Author author, AuthorMetadata metadata, int authorId)
        {
            author.Books = new List<Book>();
            author.Series = new List<Series>();

            var contributionsData = _client.ExecuteAsync<HardcoverContributionList>(AuthorContributionsQuery, new { authorId = authorId }).GetAwaiter().GetResult();
            var contributions = contributionsData?.Contributions ?? new List<HardcoverContribution>();
            WarnIfTruncated($"author {authorId}", "contributions", contributions.Count, ContributionsRowLimit);

            // Review-003 (high): contributable_type names the kind of the contribution target
            // ("Book" or "Edition"), never the contributor's role -- the previous "Author" filter
            // matched nothing and emptied Author.Books for every author. Role discrimination
            // (illustrator, translator) is deliberately not attempted: the pinned schema exposes
            // only an opaque contributor_role_id with no role vocabulary, so every Book-targeted
            // credit of the author is listed. Item3 in GetBookInfo stays role-agnostic.
            var bookIds = contributions
                .Where(x => string.Equals(x.ContributableType, "Book", StringComparison.OrdinalIgnoreCase))
                .Select(x => x.ContributableId)
                .Where(x => x > 0)
                .Distinct()
                .ToList();

            if (!bookIds.Any())
            {
                _logger.Debug("Hardcover author {0} has no Book-typed contributions", authorId);
                return;
            }

            var detail = _client.ExecuteAsync<HardcoverDetailData>(AuthorBooksQuery, new { ids = bookIds }).GetAwaiter().GetResult();
            var bookRows = detail?.Books ?? new List<HardcoverBookResource>();

            WarnIfTruncated($"author {authorId}", "books", bookRows.Count, BooksRowLimit);
            WarnIfTruncated($"author {authorId}", "editions", detail?.Editions?.Count ?? 0, EditionsRowLimit);
            WarnIfTruncated($"author {authorId}", "book_series", detail?.BookSeries?.Count ?? 0, BookSeriesRowLimit);

            if (!bookRows.Any())
            {
                _logger.Debug("Hardcover author {0}: {1} contributed book ids returned no book rows", authorId, bookIds.Count);
                return;
            }

            var editionsByBook = (detail?.Editions ?? new List<HardcoverEditionResource>())
                .GroupBy(x => x.BookId)
                .ToDictionary(x => x.Key, x => x.ToList());

            var bookDict = new Dictionary<int, Book>();
            var books = new List<Book>();

            foreach (var bookRow in bookRows)
            {
                editionsByBook.TryGetValue(bookRow.Id, out var bookEditions);

                var book = MapBook(bookRow, bookEditions);
                book.AuthorMetadata = metadata;
                bookDict.Add(bookRow.Id, book);
                books.Add(book);
            }

            author.Books = books;
            author.Series = MapSeriesLinks(detail?.BookSeries ?? new List<HardcoverBookSeriesResource>(), bookDict, authorId);
        }

        private HardcoverAuthorResource GetAuthorRow(int authorId, bool useCache)
        {
            if (useCache && TryGetCachedAuthor(authorId, out var cached))
            {
                return cached;
            }

            var data = _client.ExecuteAsync<HardcoverAuthorList>(AuthorQuery, new { id = authorId }).GetAwaiter().GetResult();
            var row = data?.Authors?.FirstOrDefault();

            if (row != null)
            {
                CacheAuthorRow(row);
            }

            return row;
        }

        private List<HardcoverAuthorResource> GetAuthorRows(List<int> ids)
        {
            var rows = new List<HardcoverAuthorResource>();
            var missing = new List<int>();

            foreach (var id in ids)
            {
                if (TryGetCachedAuthor(id, out var cached))
                {
                    rows.Add(cached);
                }
                else
                {
                    missing.Add(id);
                }
            }

            if (missing.Any())
            {
                var data = _client.ExecuteAsync<HardcoverAuthorList>(AuthorsQuery, new { ids = missing }).GetAwaiter().GetResult();
                var fetched = data?.Authors ?? new List<HardcoverAuthorResource>();

                foreach (var row in fetched)
                {
                    CacheAuthorRow(row);
                }

                rows.AddRange(fetched);
            }

            return rows;
        }

        private bool TryGetCachedAuthor(int authorId, out HardcoverAuthorResource row)
        {
            row = null;

            if (!_authorCache.TryGetValue(authorId, out var entry))
            {
                return false;
            }

            if (entry.ExpiresUtc <= DateTime.UtcNow)
            {
                // Review-002 (low): drop expired entries instead of retaining them for the
                // lifetime of the process. The key-value overload removes only the entry we
                // actually observed, so a concurrent refresh is not evicted.
                _authorCache.TryRemove(new KeyValuePair<int, CachedAuthorRow>(authorId, entry));
                return false;
            }

            row = entry.Row;
            return true;
        }

        private void CacheAuthorRow(HardcoverAuthorResource row)
        {
            _authorCache[row.Id] = new CachedAuthorRow
            {
                Row = row,
                ExpiresUtc = DateTime.UtcNow.AddMinutes(AuthorCacheMinutes)
            };
        }

        private AuthorMetadata MapAuthorMetadata(HardcoverAuthorResource row)
        {
            var name = ((row.Name.IsNotNullOrWhiteSpace() ? row.Name : row.NamePersonal) ?? string.Empty).CleanSpaces();

            var metadata = new AuthorMetadata
            {
                ForeignAuthorId = $"hc:{row.Id}",
                TitleSlug = NamespacedSlug(row.Id),
                Name = name,
                Overview = row.Bio
            };

            metadata.SortName = metadata.Name.ToLower();
            metadata.NameLastFirst = metadata.Name.ToLastFirst();
            metadata.SortNameLastFirst = metadata.NameLastFirst.ToLower();

            if (row.Bio.IsNullOrWhiteSpace())
            {
                _logger.Debug("Hardcover author {0} has no biography", row.Id);
            }

            var imageUrl = row.Image?.Url;
            if (imageUrl.IsNotNullOrWhiteSpace())
            {
                metadata.Images.Add(new MediaCover.MediaCover
                {
                    Url = imageUrl,
                    CoverType = MediaCoverTypes.Poster
                });
            }
            else
            {
                _logger.Debug("Hardcover author {0} has no cover image", row.Id);
            }

            metadata.Born = row.BornDate;
            metadata.Died = row.DeathDate;

            return metadata;
        }

        // Documented primary-contributor rule for the tuple's Item1 and for SeriesBookLink.IsPrimary:
        // prefer a contribution carrying primary_override (the only role signal the pinned schema
        // exposes), in response order; otherwise the first contribution with a positive author id.
        // Item3 stays role-agnostic and keeps every contributor. Review-003 (high): the previous
        // preference for contributable_type == "Author" was dead code -- contributable_type names
        // the target kind (Book/Edition), never a role.
        private static int ResolvePrimaryAuthorId(List<HardcoverContribution> contributions)
        {
            var primary = contributions.FirstOrDefault(x => x.PrimaryOverride == true && x.AuthorId > 0)
                ?? contributions.FirstOrDefault(x => x.AuthorId > 0);

            if (primary == null)
            {
                return 0;
            }

            return primary.AuthorId;
        }

        private Book MapBook(HardcoverBookResource row, List<HardcoverEditionResource> editions)
        {
            // The Book model exposes no Subtitle/Overview/PageCount/Images members, so those
            // upstream fields (and the book-level image) are deliberately left unmapped.
            var book = new Book
            {
                ForeignBookId = $"hc:{row.Id}",
                TitleSlug = NamespacedSlug(row.Id),
                Title = row.Title,
                CleanTitle = Parser.Parser.CleanAuthorName(row.Title),
                ReleaseDate = row.ReleaseDate,

                // books.rating is nullable upstream (unrated books); coalesce here so one
                // null cannot fail the whole batched payload (review-002 high).
                Ratings = new Ratings
                {
                    Votes = row.RatingsCount,
                    Value = Math.Round((decimal)(row.Rating ?? 0f), 2)
                },
                SeriesLinks = new List<SeriesBookLink>()
            };

            if (editions != null && editions.Any())
            {
                var monitoredId = ResolveMonitoredEditionId(row, editions);
                book.Editions = editions.Select(x => MapEdition(x, x.Id == monitoredId, row.Description)).ToList();
            }
            else
            {
                _logger.Debug("Hardcover book {0} has no editions", row.Id);
                book.Editions = new List<Edition>();
            }

            Debug.Assert(!book.Editions.Value.Any() || book.Editions.Value.Count(x => x.Monitored) == 1, "one edition monitored");

            // If the book is missing a release date, fall back to the earliest real edition release date.
            if (!book.ReleaseDate.HasValue)
            {
                var editionReleases = book.Editions.Value
                    .Where(x => x.ReleaseDate.HasValue && x.ReleaseDate.Value.Month != 1 && x.ReleaseDate.Value.Day != 1)
                    .ToList();

                if (editionReleases.Any())
                {
                    book.ReleaseDate = editionReleases.Min(x => x.ReleaseDate.Value);
                }
                else
                {
                    editionReleases = book.Editions.Value.Where(x => x.ReleaseDate.HasValue).ToList();
                    if (editionReleases.Any())
                    {
                        book.ReleaseDate = editionReleases.Min(x => x.ReleaseDate.Value);
                    }
                }
            }

            // A Hardcover book row always represents a real book record.
            book.AnyEditionOk = true;

            return book;
        }

        // Consumers require exactly one monitored edition (AddBookService, MediaCoverService,
        // Parser and ImportApprovedBooks all use .Single(x => x.Monitored)), so a missing or
        // unmatched default_ebook_edition_id falls back to the most popular, then most complete,
        // then first edition. Never zero while at least one edition exists.
        private int ResolveMonitoredEditionId(HardcoverBookResource row, List<HardcoverEditionResource> editions)
        {
            var defaultId = row.DefaultEbookEditionId;
            var monitored = defaultId.HasValue ? editions.FirstOrDefault(x => x.Id == defaultId.Value) : null;

            if (monitored == null && defaultId.HasValue)
            {
                _logger.Debug("Hardcover book {0}: default ebook edition {1} is not among its {2} editions", row.Id, defaultId.Value, editions.Count);
            }

            if (monitored == null)
            {
                monitored = editions
                    .OrderByDescending(x => x.UsersCount)
                    .ThenByDescending(x => x.Pages ?? 0)
                    .ThenBy(x => x.Id)
                    .First();

                _logger.Debug("Hardcover book {0}: no usable default ebook edition, monitoring fallback edition hc:{1}", row.Id, monitored.Id);
            }

            return monitored.Id;
        }

        // Wires series <-> book links in both directions.
        // IsPrimary compares the series' own author against the book's primary contributor; an
        // unattributed series (no author_id) is treated as primary so SkipSeriesSecondary profiles
        // do not silently drop the book.
        private List<Series> MapSeriesLinks(List<HardcoverBookSeriesResource> bookSeries, Dictionary<int, Book> bookDict, int primaryAuthorId)
        {
            var seriesDict = new Dictionary<int, Series>();

            foreach (var row in bookSeries.Where(x => x.Series != null))
            {
                if (!bookDict.TryGetValue(row.BookId, out var book))
                {
                    continue;
                }

                if (!seriesDict.TryGetValue(row.SeriesId, out var series))
                {
                    series = MapSeries(row.Series);
                    series.LinkItems = new List<SeriesBookLink>();
                    seriesDict.Add(row.SeriesId, series);

                    if (row.Series.AuthorId.GetValueOrDefault() <= 0)
                    {
                        _logger.Debug("Hardcover series {0} has no author; its links are treated as primary", series.ForeignSeriesId);
                    }
                }

                var link = new SeriesBookLink
                {
                    Book = book,
                    Series = series,
                    Position = row.Position?.ToString(CultureInfo.InvariantCulture),

                    // Review-003 (low): SeriesPosition stayed 0 for every link, so series ordering
                    // fell back to insertion order. Readarr sorts on this int; round the fractional
                    // upstream position the same way the reference implementation does.
                    // Review-001 (low): SeriesPosition is a non-nullable int, so rounding has two
                    // known consequences -- fractional positions tie after rounding (2.1 and 2.4
                    // both become 2; ties break by insertion order), and a null upstream position
                    // becomes 0, which OrderBy(SeriesPosition).First() sorts ahead of real
                    // positions (FileNameBuilder, EbookTagService, CalibreProxy). A 0 here means
                    // "rounded or missing", not a reliable first-in-series marker; the exact
                    // fractional value remains available on the Position string above.
                    SeriesPosition = (int)Math.Round(row.Position ?? 0d, MidpointRounding.AwayFromZero),
                    IsPrimary = row.Series.AuthorId.GetValueOrDefault() <= 0 || row.Series.AuthorId == primaryAuthorId
                };

                series.LinkItems.Value.Add(link);
                book.SeriesLinks.Value.Add(link);
            }

            return seriesDict.Values.OrderBy(x => x.ForeignSeriesId).ToList();
        }

        private static Edition MapEdition(HardcoverEditionResource row, bool isMonitored, string bookDescription)
        {
            var edition = new Edition
            {
                ForeignEditionId = $"hc:{row.Id}",
                TitleSlug = NamespacedSlug(row.Id),
                Title = row.Title.IsNotNullOrWhiteSpace() ? row.Title.CleanSpaces() : row.Title,
                Isbn13 = row.Isbn13,
                Asin = row.Asin,
                Language = row.Language?.Code2,
                Publisher = row.Publisher?.Name,
                PageCount = row.Pages ?? 0,
                ReleaseDate = row.ReleaseDate,
                Format = row.EditionFormat.IsNotNullOrWhiteSpace() ? row.EditionFormat : row.PhysicalFormat,

                // Review-003 (high): the book description lives on Edition.Overview in Readarr --
                // Book has no Overview member -- and BookInfoProxy maps books.description onto
                // every edition. Leaving it unmapped emptied the description in the book detail,
                // search and calendar surfaces. Missing upstream stays null; never substitute.
                Overview = bookDescription,
                Monitored = isMonitored
            };

            var imageUrl = row.Image?.Url;
            if (imageUrl.IsNotNullOrWhiteSpace())
            {
                edition.Images.Add(new MediaCover.MediaCover
                {
                    Url = imageUrl,
                    CoverType = MediaCoverTypes.Cover
                });
            }

            return edition;
        }

        private static Series MapSeries(HardcoverSeriesResource row)
        {
            var series = new Series
            {
                ForeignSeriesId = $"hc:{row.Id}",
                Title = row.Name,
                Description = row.Description,
                WorkCount = row.BooksCount
            };

            return series;
        }

        private sealed class CachedAuthorRow
        {
            public HardcoverAuthorResource Row { get; set; }
            public DateTime ExpiresUtc { get; set; }
        }

        public class HardcoverImage
        {
            [JsonPropertyName("url")]
            public string Url { get; set; }
        }

        public class HardcoverAuthorResource
        {
            [JsonPropertyName("id")]
            public int Id { get; set; }

            [JsonPropertyName("name")]
            public string Name { get; set; }

            [JsonPropertyName("name_personal")]
            public string NamePersonal { get; set; }

            [JsonPropertyName("bio")]
            public string Bio { get; set; }

            [JsonPropertyName("image")]
            public HardcoverImage Image { get; set; }

            [JsonPropertyName("born_date")]
            public DateTime? BornDate { get; set; }

            [JsonPropertyName("death_date")]
            public DateTime? DeathDate { get; set; }
        }

        public class HardcoverAuthorList
        {
            [JsonPropertyName("authors")]
            public List<HardcoverAuthorResource> Authors { get; set; }
        }

        public class HardcoverBookResource
        {
            [JsonPropertyName("id")]
            public int Id { get; set; }

            [JsonPropertyName("title")]
            public string Title { get; set; }

            // Review-003 (high): the field was selected in BookFields but had no model member,
            // so STJson dropped it silently and every edition shipped with an empty Overview.
            [JsonPropertyName("description")]
            public string Description { get; set; }

            [JsonPropertyName("release_date")]
            public DateTime? ReleaseDate { get; set; }

            [JsonPropertyName("rating")]
            public float? Rating { get; set; }

            [JsonPropertyName("ratings_count")]
            public int RatingsCount { get; set; }

            [JsonPropertyName("default_ebook_edition_id")]
            public int? DefaultEbookEditionId { get; set; }

            [JsonPropertyName("editions")]
            public List<HardcoverEditionResource> Editions { get; set; }

            [JsonPropertyName("contributions")]
            public List<HardcoverSearchContribution> Contributions { get; set; }
        }

        public class HardcoverEditionResource
        {
            [JsonPropertyName("id")]
            public int Id { get; set; }

            [JsonPropertyName("book_id")]
            public int BookId { get; set; }

            [JsonPropertyName("title")]
            public string Title { get; set; }

            [JsonPropertyName("isbn_13")]
            public string Isbn13 { get; set; }

            [JsonPropertyName("asin")]
            public string Asin { get; set; }

            [JsonPropertyName("pages")]
            public int? Pages { get; set; }

            [JsonPropertyName("release_date")]
            public DateTime? ReleaseDate { get; set; }

            [JsonPropertyName("publisher")]
            public HardcoverPublisherResource Publisher { get; set; }

            [JsonPropertyName("language")]
            public HardcoverLanguageResource Language { get; set; }

            [JsonPropertyName("image")]
            public HardcoverImage Image { get; set; }

            [JsonPropertyName("edition_format")]
            public string EditionFormat { get; set; }

            [JsonPropertyName("physical_format")]
            public string PhysicalFormat { get; set; }

            [JsonPropertyName("users_count")]
            public int UsersCount { get; set; }
        }

        public class HardcoverPublisherResource
        {
            [JsonPropertyName("name")]
            public string Name { get; set; }
        }

        public class HardcoverLanguageResource
        {
            [JsonPropertyName("code2")]
            public string Code2 { get; set; }
        }

        public class HardcoverBookSeriesResource
        {
            [JsonPropertyName("book_id")]
            public int BookId { get; set; }

            [JsonPropertyName("series_id")]
            public int SeriesId { get; set; }

            [JsonPropertyName("position")]
            public double? Position { get; set; }

            [JsonPropertyName("series")]
            public HardcoverSeriesResource Series { get; set; }
        }

        public class HardcoverSeriesResource
        {
            [JsonPropertyName("id")]
            public int Id { get; set; }

            [JsonPropertyName("name")]
            public string Name { get; set; }

            [JsonPropertyName("description")]
            public string Description { get; set; }

            [JsonPropertyName("books_count")]
            public int BooksCount { get; set; }

            [JsonPropertyName("author_id")]
            public int? AuthorId { get; set; }
        }

        public class HardcoverContribution
        {
            [JsonPropertyName("author_id")]
            public int AuthorId { get; set; }

            // Review-003 (critical): contributable_id is the polymorphic link column (the book or
            // edition id); the pinned SDL's contributions type has no book_id column.
            [JsonPropertyName("contributable_id")]
            public int ContributableId { get; set; }

            [JsonPropertyName("contributable_type")]
            public string ContributableType { get; set; }

            // Review-003 (high): primary_override is the only role signal upstream exposes; it
            // drives ResolvePrimaryAuthorId.
            [JsonPropertyName("primary_override")]
            public bool? PrimaryOverride { get; set; }
        }

        public class HardcoverContributionList
        {
            [JsonPropertyName("contributions")]
            public List<HardcoverContribution> Contributions { get; set; }
        }

        // Response shape of the multi-root BookDetailQuery and AuthorBooksQuery: one data object
        // carrying the books/editions/book_series (and, for books, contributions) root lists.
        public class HardcoverDetailData
        {
            [JsonPropertyName("books")]
            public List<HardcoverBookResource> Books { get; set; }

            [JsonPropertyName("editions")]
            public List<HardcoverEditionResource> Editions { get; set; }

            [JsonPropertyName("book_series")]
            public List<HardcoverBookSeriesResource> BookSeries { get; set; }

            [JsonPropertyName("contributions")]
            public List<HardcoverContribution> Contributions { get; set; }
        }
    }
}
