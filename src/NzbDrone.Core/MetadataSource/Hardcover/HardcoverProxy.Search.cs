using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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

        // Discovery-specific contribution selection. The schema's contributions table has NO
        // book_id column: a contribution points at the entity it was contributed to via
        // contributable_type/contributable_id (with a `book` relationship), and carries the
        // contributor's role in contributor_role { name } plus the explicit primary_override flag.
        // Defined here (not Info.cs's ContributionFields) so discovery is decoupled from the
        // H-073 detail path, which selects the same columns for its own (blocked) rework.
        private const string DiscoveryContributionFields = @"
                author_id
                contributable_id
                primary_override
                contributor_role { name }";

        // One multi-root hydration query per batch of book ids: book rows, all their editions and
        // their contributions in a single round trip, so discovery never fans out one query per
        // hit. Contributions are filtered through the `book` relationship and keyed by
        // contributable_id — there is no book_id column on contributions (review F1).
        private const string SearchBookHydrateQuery = @"
            query HardcoverSearchBookHydrate($ids: [Int!]!) {
              books(where: {id: {_in: $ids}}) {" + BookFields + @"
              }
              editions(where: {book_id: {_in: $ids}}) {" + EditionFields + @"
              }
              contributions(where: {book: {id: {_in: $ids}}}) {" + DiscoveryContributionFields + @"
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

            var data = _client.ExecuteAsync<HardcoverDetailData>(EditionsByIsbnQuery, new { isbn = NormaliseIsbn(isbn) }).GetAwaiter().GetResult();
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

            // Mirror the retired BookInfoProxy.SearchForNewEntity shape: the book half carries only
            // the default/monitored edition, keeping the entity-search response small (review F8).
            foreach (var book in SearchForNewBook(title, null, getAllEditions: false))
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
        // attributes each book its primary contributor. Books with no resolvable author are
        // skipped: the API consumer (SearchController) dereferences book.Author.Value and
        // book.Editions.Value.Single(x => x.Monitored) unguarded, so a discovery Book without an
        // author would 500 the whole search response (review F3). Books with zero edition rows
        // are skipped for the same reason (H-077).
        //
        // The contributions root is filtered through the `book` relationship and keyed by
        // contributable_id: the schema's contributions table has no book_id column — the book side
        // is contributable_type/contributable_id, reachable via the `book` relationship (review F1).
        private List<Book> HydrateBooks(List<int> bookIds, bool getAllEditions)
        {
            var books = new List<Book>();

            if (!bookIds.Any())
            {
                return books;
            }

            var data = _client.ExecuteAsync<HardcoverSearchHydrateData>(SearchBookHydrateQuery, new { ids = bookIds }).GetAwaiter().GetResult();
            var bookRows = data?.Books ?? new List<HardcoverBookResource>();

            if (!bookRows.Any())
            {
                _logger.Debug("Hardcover search: {0} book ids returned no book rows", bookIds.Count);
                return books;
            }

            var editionsByBook = (data?.Editions ?? new List<HardcoverEditionResource>()).GroupBy(x => x.BookId).ToDictionary(x => x.Key, x => x.ToList());
            var contributionsByBook = (data?.Contributions ?? new List<HardcoverSearchContribution>())
                .Where(x => x.ContributableId > 0)
                .GroupBy(x => x.ContributableId)
                .ToDictionary(x => x.Key, x => x.ToList());

            var primaryAuthorIds = new List<int>();
            var primaryAuthorIdByBook = new Dictionary<int, int>();

            foreach (var row in bookRows)
            {
                contributionsByBook.TryGetValue(row.Id, out var contributions);
                var primaryAuthorId = ResolveDiscoveryPrimaryAuthorId(contributions ?? new List<HardcoverSearchContribution>());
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
                if (!primaryAuthorIdByBook.TryGetValue(row.Id, out var primaryAuthorId) ||
                    primaryAuthorId <= 0 ||
                    !metadataByAuthorId.TryGetValue(primaryAuthorId, out var metadata))
                {
                    _logger.Debug("Hardcover book {0}: no attributed author in discovery results; skipping because consumers dereference Author unguarded", row.Id);
                    continue;
                }

                editionsByBook.TryGetValue(row.Id, out var editions);
                var bookEditions = editions ?? new List<HardcoverEditionResource>();

                if (!getAllEditions && bookEditions.Any())
                {
                    // Attach exactly the monitored edition so consumers' .Single(x => x.Monitored)
                    // always resolves. Fall back to the popularity-ranked edition when the book row
                    // names no default ebook edition, instead of returning zero editions (review F5).
                    var monitoredId = ResolveMonitoredEditionId(row, bookEditions);
                    bookEditions = bookEditions.Where(x => x.Id == monitoredId).ToList();
                }

                // A book with zero edition rows is skipped, not returned: SearchController's
                // MapToResource dereferences book.Editions.Value.Single(x => x.Monitored)
                // unguarded, so one edition-less hit would 500 the whole search response (H-077).
                // The check sits after the narrowing above so both getAllEditions modes are
                // covered by construction; the narrowing can never empty a non-empty list.
                if (!bookEditions.Any())
                {
                    _logger.Debug("Hardcover book {0}: no editions in discovery results; skipping because consumers dereference Editions unguarded", row.Id);
                    continue;
                }

                var book = MapBook(row, bookEditions);
                book.AuthorMetadata = metadata;
                book.Author = new Author { Metadata = metadata, CleanName = Parser.Parser.CleanAuthorName(metadata.Name) };
                books.Add(book);
            }

            return books;
        }

        // Discovery-local primary-contributor resolution (review F4). The schema puts the
        // contributor's role in contributor_role { name } and the explicit primary flag in
        // primary_override; contributable_type only describes the entity contributed to. Rank:
        // 1) an explicit primary_override = true, 2) a contributor whose role reads as an author,
        // 3) the first contributor with a positive author id. Info.cs's ResolvePrimaryAuthorId is
        // left untouched for H-073's blocked rework.
        private static int ResolveDiscoveryPrimaryAuthorId(List<HardcoverSearchContribution> contributions)
        {
            if (contributions == null)
            {
                return 0;
            }

            var overridden = contributions.FirstOrDefault(x => x.PrimaryOverride == true && x.AuthorId > 0);
            if (overridden != null)
            {
                return overridden.AuthorId;
            }

            var authorRole = contributions.FirstOrDefault(x => IsAuthorRole(x.ContributorRole?.Name) && x.AuthorId > 0);
            if (authorRole != null)
            {
                return authorRole.AuthorId;
            }

            return contributions.FirstOrDefault(x => x.AuthorId > 0)?.AuthorId ?? 0;
        }

        private static bool IsAuthorRole(string roleName)
        {
            return roleName.IsNotNullOrWhiteSpace() && roleName.Contains("author", StringComparison.OrdinalIgnoreCase);
        }

        // Hardcover stores ISBNs without separators, so strip hyphens/whitespace before querying;
        // '978-0-441-01359-3' must match the same edition as '9780441013593' (review F7).
        private static string NormaliseIsbn(string isbn)
        {
            if (isbn == null)
            {
                return null;
            }

            var builder = new StringBuilder(isbn.Length);

            foreach (var c in isbn)
            {
                if (!char.IsWhiteSpace(c) && c != '-')
                {
                    builder.Append(c);
                }
            }

            return builder.ToString();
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

        // Discovery-specific contribution shape. The schema's contributions table keys the entity a
        // contribution was made to via contributable_type/contributable_id (there is no book_id
        // column) and carries the contributor's role plus the explicit primary_override flag. Kept
        // separate from Info.cs's HardcoverContribution so discovery is decoupled from H-073.
        public class HardcoverSearchContribution
        {
            [JsonPropertyName("author_id")]
            public int AuthorId { get; set; }

            [JsonPropertyName("contributable_id")]
            public int ContributableId { get; set; }

            [JsonPropertyName("primary_override")]
            public bool? PrimaryOverride { get; set; }

            [JsonPropertyName("contributor_role")]
            public HardcoverContributorRoleResource ContributorRole { get; set; }
        }

        public class HardcoverContributorRoleResource
        {
            [JsonPropertyName("name")]
            public string Name { get; set; }
        }

        // Response shape of the discovery hydration query: book rows, their editions and their
        // contributions in one round trip.
        public class HardcoverSearchHydrateData
        {
            [JsonPropertyName("books")]
            public List<HardcoverBookResource> Books { get; set; }

            [JsonPropertyName("editions")]
            public List<HardcoverEditionResource> Editions { get; set; }

            [JsonPropertyName("contributions")]
            public List<HardcoverSearchContribution> Contributions { get; set; }
        }
    }
}
