using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Books;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    // Discovery surface (ticket 2 of 4 in the native Hardcover chain): the search methods that
    // turn Hardcover hits into Readarr model objects. The class deliberately implements NO
    // NzbDrone.Core.MetadataSource interface yet — the container auto-registers every concrete
    // class by the interfaces it implements, so implementing IProvideBookInfo/IProvideAuthorInfo
    // here would silently displace BookInfoProxy before ticket 4 retires it. Ticket 4 adds the
    // interface list as a one-line change.
    //
    // Shared mapping helpers (MapBook, MapEdition, MapAuthorMetadata, GetAuthorRows,
    // ResolvePrimaryAuthorId), the selection-set constants and the response resource classes all
    // live in HardcoverProxy.Info.cs and are reused here; this partial adds discovery queries,
    // discovery-only helpers and the search/mapping response shapes below.
    public partial class HardcoverProxy
    {
        // Discovery search page size, fixed by the ticket.
        private const int SearchPerPage = 10;

        // Full-text search returns only ids (results is jsonb and is deliberately not parsed);
        // ids are hydrated through the table queries below. query_type is inlined as a literal —
        // it is never user input — and the user-controlled text travels as the $query variable.
        private const string BookSearchQuery = @"
            query HardcoverBookSearch($query: String!, $perPage: Int!) {
              search(query: $query, query_type: ""Book"", page: 1, per_page: $perPage) {
                ids
                error
              }
            }";

        private const string AuthorSearchQuery = @"
            query HardcoverAuthorSearch($query: String!, $perPage: Int!) {
              search(query: $query, query_type: ""Author"", page: 1, per_page: $perPage) {
                ids
                error
              }
            }";

        // One multi-root hydration query per batch of book ids (same shape as the BookDetailQuery
        // and AuthorBooksQuery siblings in Info.cs): book rows, all their editions and their
        // contributions in a single round trip, so discovery never fans out one query per hit.
        private const string SearchBookHydrateQuery = @"
            query HardcoverSearchBookHydrate($ids: [Int!]!) {
              books(where: {id: {_in: $ids}}) {" + BookFields + @"
              }
              editions(where: {book_id: {_in: $ids}}) {" + EditionFields + @"
              }
              contributions(where: {book_id: {_in: $ids}}) {" + ContributionFields + @"
              }
            }";

        private const string EditionsByIsbnQuery = @"
            query HardcoverEditionsByIsbn($isbn: String!) {
              editions(where: {_or: [{isbn_13: {_eq: $isbn}}, {isbn_10: {_eq: $isbn}}]}, limit: 10) {" + EditionFields + @"
              }
            }";

        private const string EditionsByAsinQuery = @"
            query HardcoverEditionsByAsin($asin: String!) {
              editions(where: {asin: {_eq: $asin}}, limit: 10) {" + EditionFields + @"
              }
            }";

        // book_mappings.external_id is String! in the pinned schema, so the Goodreads id is sent
        // as a string. The Goodreads platform row's name value is unverified at runtime: an
        // exact-name match only, and a miss returns no books with one debug log line — never a
        // fabricated mapping and never a throw.
        private const string GoodreadsMappingsQuery = @"
            query HardcoverGoodreadsMappings($externalId: String!) {
              book_mappings(where: {platform: {name: {_eq: ""Goodreads""}}, external_id: {_eq: $externalId}}) {
                book_id
                edition_id
                platform { id name }
              }
            }";

        public List<Book> SearchForNewBook(string title, string author, bool getAllEditions = true)
        {
            var query = BuildSearchQuery(title, author);

            if (string.IsNullOrWhiteSpace(query))
            {
                _logger.Debug("Hardcover book search was given an empty query");
                return new List<Book>();
            }

            var bookIds = RunSearch(query, BookSearchQuery);

            return HydrateBooks(bookIds, getAllEditions);
        }

        public List<Book> SearchByIsbn(string isbn)
        {
            if (isbn.IsNullOrWhiteSpace())
            {
                _logger.Debug("Hardcover ISBN search was given an empty identifier");
                return new List<Book>();
            }

            var data = _client.ExecuteAsync<HardcoverDetailData>(EditionsByIsbnQuery, new { isbn = isbn.Trim() }).GetAwaiter().GetResult();
            var editions = data?.Editions ?? new List<HardcoverEditionResource>();

            if (!editions.Any())
            {
                _logger.Debug("Hardcover found no editions for ISBN {0}", isbn);
                return new List<Book>();
            }

            // The ISBN identifies one edition, but the result is books: every edition of the
            // matched books is attached so the add flow can offer the full choice.
            return HydrateBooks(EditionBookIds(editions), true);
        }

        public List<Book> SearchByAsin(string asin)
        {
            if (asin.IsNullOrWhiteSpace())
            {
                _logger.Debug("Hardcover ASIN search was given an empty identifier");
                return new List<Book>();
            }

            var data = _client.ExecuteAsync<HardcoverDetailData>(EditionsByAsinQuery, new { asin = asin.Trim() }).GetAwaiter().GetResult();
            var editions = data?.Editions ?? new List<HardcoverEditionResource>();

            if (!editions.Any())
            {
                _logger.Debug("Hardcover found no editions for ASIN {0}", asin);
                return new List<Book>();
            }

            return HydrateBooks(EditionBookIds(editions), true);
        }

        public List<Book> SearchByGoodreadsBookId(int goodreadsId, bool getAllEditions)
        {
            var data = _client.ExecuteAsync<HardcoverGoodreadsMappingData>(GoodreadsMappingsQuery, new { externalId = goodreadsId.ToString() }).GetAwaiter().GetResult();
            var mappings = data?.BookMappings ?? new List<HardcoverGoodreadsMapping>();

            if (!mappings.Any())
            {
                _logger.Debug("Hardcover has no book_mappings row for Goodreads id {0} under platform name 'Goodreads'; returning no books", goodreadsId);
                return new List<Book>();
            }

            var bookIds = mappings.Select(x => x.BookId).Where(x => x > 0).Distinct().ToList();

            return HydrateBooks(bookIds, getAllEditions);
        }

        public List<Author> SearchForNewAuthor(string title)
        {
            if (title.IsNullOrWhiteSpace())
            {
                _logger.Debug("Hardcover author search was given an empty query");
                return new List<Author>();
            }

            var authorIds = RunSearch(title, AuthorSearchQuery);

            if (!authorIds.Any())
            {
                return new List<Author>();
            }

            var rows = GetAuthorRows(authorIds);

            if (!rows.Any())
            {
                _logger.Debug("Hardcover author search: {0} author ids returned no author rows", authorIds.Count);
                return new List<Author>();
            }

            return rows.Select(MapSearchAuthor).ToList();
        }

        // Authors first, then books, mirroring BookInfoProxy.SearchForNewEntity's shape. Both
        // halves are de-duplicated on their foreign id (assumption flagged for review: the exact
        // BookInfoProxy de-duplication behaviour was not copied because the class is off-limits
        // for this ticket).
        public List<object> SearchForNewEntity(string title)
        {
            var results = new List<object>();

            if (title.IsNullOrWhiteSpace())
            {
                return results;
            }

            var seenAuthorIds = new HashSet<string>();
            foreach (var author in SearchForNewAuthor(title))
            {
                if (seenAuthorIds.Add(author.ForeignAuthorId))
                {
                    results.Add(author);
                }
            }

            var seenBookIds = new HashSet<string>();
            foreach (var book in SearchForNewBook(title, null))
            {
                if (seenBookIds.Add(book.ForeignBookId))
                {
                    results.Add(book);
                }
            }

            return results;
        }

        private static string BuildSearchQuery(string title, string author)
        {
            var parts = new List<string>();

            if (title.IsNotNullOrWhiteSpace())
            {
                parts.Add(title.Trim());
            }

            if (author.IsNotNullOrWhiteSpace())
            {
                parts.Add(author.Trim());
            }

            return string.Join(" ", parts);
        }

        private List<int> RunSearch(string query, string searchQuery)
        {
            var data = _client.ExecuteAsync<HardcoverSearchData>(searchQuery, new { query, perPage = SearchPerPage }).GetAwaiter().GetResult();
            var output = data?.Search;

            if (output == null)
            {
                _logger.Debug("Hardcover search for {0} returned no search output", query);
                return new List<int>();
            }

            if (!output.Error.IsNullOrWhiteSpace())
            {
                _logger.Debug("Hardcover search for {0} reported an error: {1}", query, output.Error);
            }

            return (output.Ids ?? new List<int>()).Where(x => x > 0).Distinct().ToList();
        }

        private static List<int> EditionBookIds(List<HardcoverEditionResource> editions)
        {
            return editions.Select(x => x.BookId).Where(x => x > 0).Distinct().ToList();
        }

        // Hydrates book rows from ids (search hits, edition book_ids or Goodreads mappings) and
        // attributes each book its primary contributor, mirroring GetBookInfo's author wiring:
        // the same AuthorMetadata instance is shared between book.AuthorMetadata and book.Author.
        // Editions are fetched for every hit in one batched query regardless of getAllEditions;
        // the flag only decides what is attached to the mapped Book.
        private List<Book> HydrateBooks(List<int> bookIds, bool getAllEditions)
        {
            var books = new List<Book>();

            if (!bookIds.Any())
            {
                return books;
            }

            var data = _client.ExecuteAsync<HardcoverDetailData>(SearchBookHydrateQuery, new { ids = bookIds }).GetAwaiter().GetResult();
            var bookRows = data?.Books ?? new List<HardcoverBookResource>();

            if (!bookRows.Any())
            {
                _logger.Debug("Hardcover search: {0} book ids returned no book rows", bookIds.Count);
                return books;
            }

            var editionsByBook = (data?.Editions ?? new List<HardcoverEditionResource>()).GroupBy(x => x.BookId).ToDictionary(x => x.Key, x => x.ToList());
            var contributionsByBook = (data?.Contributions ?? new List<HardcoverContribution>()).Where(x => x.BookId > 0).GroupBy(x => x.BookId).ToDictionary(x => x.Key, x => x.ToList());

            var primaryAuthorIds = new List<int>();
            var primaryAuthorIdByBook = new Dictionary<int, int>();

            foreach (var row in bookRows)
            {
                contributionsByBook.TryGetValue(row.Id, out var contributions);
                var primaryAuthorId = ResolvePrimaryAuthorId(contributions ?? new List<HardcoverContribution>());
                primaryAuthorIdByBook[row.Id] = primaryAuthorId;

                if (primaryAuthorId > 0 && !primaryAuthorIds.Contains(primaryAuthorId))
                {
                    primaryAuthorIds.Add(primaryAuthorId);
                }
            }

            var metadataByAuthorId = primaryAuthorIds.Any()
                ? GetAuthorRows(primaryAuthorIds).GroupBy(x => x.Id).ToDictionary(x => x.Key, x => MapAuthorMetadata(x.First()))
                : new Dictionary<int, AuthorMetadata>();

            foreach (var row in bookRows)
            {
                editionsByBook.TryGetValue(row.Id, out var editions);
                var bookEditions = editions ?? new List<HardcoverEditionResource>();

                if (!getAllEditions)
                {
                    // Attach only the default ebook edition when the book row names one;
                    // otherwise the book is returned with no editions attached.
                    bookEditions = row.DefaultEbookEditionId.HasValue
                        ? bookEditions.Where(x => x.Id == row.DefaultEbookEditionId.Value).ToList()
                        : new List<HardcoverEditionResource>();
                }

                var book = MapBook(row, bookEditions);

                if (primaryAuthorIdByBook.TryGetValue(row.Id, out var primaryAuthorId) &&
                    primaryAuthorId > 0 && metadataByAuthorId.TryGetValue(primaryAuthorId, out var metadata))
                {
                    book.AuthorMetadata = metadata;
                    book.Author = new Author { Metadata = metadata, CleanName = Parser.Parser.CleanAuthorName(metadata.Name) };
                }
                else
                {
                    _logger.Debug("Hardcover book {0}: no attributed author in discovery results", row.Id);
                }

                books.Add(book);
            }

            return books;
        }

        private Author MapSearchAuthor(HardcoverAuthorResource row)
        {
            var metadata = MapAuthorMetadata(row);

            var author = new Author
            {
                Metadata = metadata,
                CleanName = Parser.Parser.CleanAuthorName(metadata.Name)
            };

            // Discovery results never carry a book or series payload, but consumers dereference
            // author.Books.Value / author.Series.Value, so seed both collections (the same rule
            // MapAuthorBooks documents in Info.cs).
            author.Books = new List<Book>();
            author.Series = new List<Series>();

            return author;
        }

        // Response shape of the search root: SearchOutput { ids, error, ... }. Only ids and error
        // are selected; results (jsonb) is deliberately not requested.
        public class HardcoverSearchOutput
        {
            [JsonPropertyName("ids")]
            public List<int> Ids { get; set; }

            [JsonPropertyName("error")]
            public string Error { get; set; }
        }

        public class HardcoverSearchData
        {
            [JsonPropertyName("search")]
            public HardcoverSearchOutput Search { get; set; }
        }

        public class HardcoverGoodreadsMapping
        {
            [JsonPropertyName("book_id")]
            public int BookId { get; set; }

            [JsonPropertyName("edition_id")]
            public int? EditionId { get; set; }

            [JsonPropertyName("platform")]
            public HardcoverPlatformResource Platform { get; set; }
        }

        public class HardcoverPlatformResource
        {
            [JsonPropertyName("id")]
            public int Id { get; set; }

            [JsonPropertyName("name")]
            public string Name { get; set; }
        }

        public class HardcoverGoodreadsMappingData
        {
            [JsonPropertyName("book_mappings")]
            public List<HardcoverGoodreadsMapping> BookMappings { get; set; }
        }
    }
}
