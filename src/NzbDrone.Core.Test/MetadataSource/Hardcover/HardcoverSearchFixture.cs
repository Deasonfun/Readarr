using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.MediaCover;
using NzbDrone.Core.MetadataSource.Hardcover;

namespace NzbDrone.Core.Test.MetadataSource.Hardcover
{
    [TestFixture]
    public class HardcoverSearchFixture
    {
        private const string BookSearchJson = @"{ ""search"": { ""ids"": [77], ""error"": null } }";
        private const string AuthorSearchJson = @"{ ""search"": { ""ids"": [123], ""error"": null } }";
        private const string EmptySearchJson = @"{ ""search"": { ""ids"": [], ""error"": null } }";

        private const string BookHydrateJson = @"{
  ""books"": [{
    ""id"": 77,
    ""title"": ""Dune"",
    ""release_date"": ""1965-08-01"",
    ""rating"": 4.4,
    ""ratings_count"": 120,
    ""default_ebook_edition_id"": 2
  }],
  ""editions"": [
    {
      ""id"": 1,
      ""book_id"": 77,
      ""title"": ""Dune Paperback"",
      ""isbn_13"": ""9780441013593"",
      ""asin"": ""B000011JLX"",
      ""pages"": 412,
      ""release_date"": ""2004-12-01"",
      ""publisher"": { ""name"": ""Chilton"" },
      ""language"": { ""code2"": ""en"" },
      ""edition_format"": ""Paperback"",
      ""users_count"": 100,
      ""image"": { ""url"": ""https://img.hardcover.app/editions/1.jpg"" }
    },
    {
      ""id"": 2,
      ""book_id"": 77,
      ""title"": ""Dune Ebook"",
      ""edition_format"": ""Ebook"",
      ""users_count"": 200
    }
  ],
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true, ""contributor_role"": { ""name"": ""Author"" } }]
}";

        private const string AuthorRowJson = @"{
  ""authors"": [{
    ""id"": 123,
    ""name"": ""Frank Herbert"",
    ""bio"": ""Author of Dune."",
    ""image"": { ""url"": ""https://img.hardcover.app/authors/123.jpg"" }
  }]
}";

        private const string IsbnEditionsJson = @"{ ""editions"": [{ ""id"": 1, ""book_id"": 77, ""isbn_13"": ""9780441013593"" }] }";
        private const string EmptyEditionsJson = @"{ ""editions"": [] }";
        private const string GoodreadsMappingJson = @"{ ""book_mappings"": [{ ""book_id"": 77, ""edition_id"": 2, ""platform"": { ""id"": 1, ""name"": ""Goodreads"" } }] }";
        private const string EmptyMappingsJson = @"{ ""book_mappings"": [] }";
        private const string SearchBook88Json = @"{ ""search"": { ""ids"": [88], ""error"": null } }";
        private const string SearchBook99Json = @"{ ""search"": { ""ids"": [99], ""error"": null } }";

        // Book 88 names no default ebook edition: discovery must still attach exactly one (the
        // monitored fallback), never zero editions (review F5).
        private const string NoDefaultEditionHydrateJson = @"{
  ""books"": [{
    ""id"": 88,
    ""title"": ""Foundation"",
    ""release_date"": ""1951-05-01"",
    ""rating"": 4.2,
    ""ratings_count"": 50,
    ""default_ebook_edition_id"": null
  }],
  ""editions"": [
    { ""id"": 10, ""book_id"": 88, ""title"": ""Foundation Paperback"", ""edition_format"": ""Paperback"", ""users_count"": 50 },
    { ""id"": 11, ""book_id"": 88, ""title"": ""Foundation Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 80 }
  ],
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 88, ""contributable_type"": ""Book"", ""contributor_role"": { ""name"": ""Author"" } }]
}";

        // A book with no contributions at all: discovery must skip it rather than return a Book with
        // a null Author, which the API consumer dereferences unguarded (review F3).
        private const string NoContributionsHydrateJson = @"{
  ""books"": [{
    ""id"": 99,
    ""title"": ""Orphan Book"",
    ""release_date"": ""2000-01-01"",
    ""rating"": 3.0,
    ""ratings_count"": 10,
    ""default_ebook_edition_id"": 1
  }],
  ""editions"": [ { ""id"": 1, ""book_id"": 99, ""title"": ""Orphan Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 5 } ],
  ""contributions"": []
}";

        // Book 66 has a resolvable author but zero edition rows: discovery must skip it rather
        // than return a Book with no editions, which the API consumer dereferences via
        // Editions.Value.Single(x => x.Monitored) unguarded (H-077).
        private const string SearchBook6677Json = @"{ ""search"": { ""ids"": [66, 77], ""error"": null } }";
        private const string EditionlessBookHydrateJson = @"{
  ""books"": [
    { ""id"": 66, ""title"": ""Editionless Ghost"", ""release_date"": ""1999-01-01"", ""rating"": 2.0, ""ratings_count"": 5, ""default_ebook_edition_id"": null },
    { ""id"": 77, ""title"": ""Dune"", ""release_date"": ""1965-08-01"", ""rating"": 4.4, ""ratings_count"": 120, ""default_ebook_edition_id"": 2 }
  ],
  ""editions"": [
    { ""id"": 1, ""book_id"": 77, ""title"": ""Dune Paperback"", ""edition_format"": ""Paperback"", ""users_count"": 100 },
    { ""id"": 2, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 200 }
  ],
  ""contributions"": [
    { ""author_id"": 123, ""contributable_id"": 66, ""contributable_type"": ""Book"", ""contributor_role"": { ""name"": ""Author"" } },
    { ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true, ""contributor_role"": { ""name"": ""Author"" } }
  ]
}";

        // Both contributors resolve, so the F4 ranking tests can tell which one was chosen.
        private const string MultiAuthorRowJson = @"{
  ""authors"": [
    { ""id"": 456, ""name"": ""Alternate Contributor"", ""bio"": ""Not the primary author."" },
    { ""id"": 123, ""name"": ""Frank Herbert"", ""bio"": ""Author of Dune."" }
  ]
}";

        // Book 77 with two contributors: the Illustrator row carries primary_override = true while
        // the Author-role row does not. The explicit override must win (review F4).
        private const string PrimaryOverrideHydrateJson = @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""release_date"": ""1965-08-01"", ""rating"": 4.4, ""ratings_count"": 120, ""default_ebook_edition_id"": 2 }],
  ""editions"": [ { ""id"": 2, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 200 } ],
  ""contributions"": [
    { ""author_id"": 456, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": false, ""contributor_role"": { ""name"": ""Author"" } },
    { ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true, ""contributor_role"": { ""name"": ""Illustrator"" } }
  ]
}";

        // Book 77 with two contributors and no primary_override: the Author-role row is listed
        // second, so role ranking (not row order) must pick it over the Translator (review F4).
        private const string AuthorRoleHydrateJson = @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""release_date"": ""1965-08-01"", ""rating"": 4.4, ""ratings_count"": 120, ""default_ebook_edition_id"": 2 }],
  ""editions"": [ { ""id"": 2, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 200 } ],
  ""contributions"": [
    { ""author_id"": 456, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": false, ""contributor_role"": { ""name"": ""Translator"" } },
    { ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": false, ""contributor_role"": { ""name"": ""Author"" } }
  ]
}";

        private FakeHardcoverClient _client;
        private HardcoverProxy _subject;

        [SetUp]
        public void SetUp()
        {
            _client = new FakeHardcoverClient();
            _subject = new HardcoverProxy(_client);
        }

        [Test]
        public void should_map_book_search_hits_with_attribution_and_editions()
        {
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            var results = _subject.SearchForNewBook("Dune", "Frank Herbert");

            Assert.That(results, Has.Count.EqualTo(1));

            var book = results[0];
            Assert.That(book.ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(book.Title, Is.EqualTo("Dune"));
            Assert.That(book.ReleaseDate, Is.EqualTo(new DateTime(1965, 8, 1)));
            Assert.That(book.Ratings.Votes, Is.EqualTo(120));
            Assert.That(book.Editions.Value, Has.Count.EqualTo(2));
            Assert.That(book.Editions.Value.All(x => x.ForeignEditionId.StartsWith("hc:")), Is.True);
            Assert.That(book.Editions.Value.Single(x => x.Monitored).ForeignEditionId, Is.EqualTo("hc:2"));
            Assert.That(book.Editions.Value[0].Images[0].CoverType, Is.EqualTo(MediaCoverTypes.Cover));
            Assert.That(book.AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(book.AuthorMetadata.Value.Name, Is.EqualTo("Frank Herbert"));
            Assert.That(book.Author.Value.Metadata.Value, Is.SameAs(book.AuthorMetadata.Value));
            Assert.That(book.CleanTitle, Is.Not.Null.And.Not.Empty);

            // The author is appended to the query string and the page size is pinned to 10.
            Assert.That(_client.VariablesByOperation["HardcoverBookSearch"], Does.Contain("Dune Frank Herbert"));
            Assert.That(_client.VariablesByOperation["HardcoverBookSearch"], Does.Contain("\"perPage\":10"));
        }

        [Test]
        public void should_attach_only_the_default_ebook_edition_when_get_all_editions_is_false()
        {
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            var results = _subject.SearchForNewBook("Dune", null, false);

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].Editions.Value, Has.Count.EqualTo(1));
            Assert.That(results[0].Editions.Value[0].ForeignEditionId, Is.EqualTo("hc:2"));
            Assert.That(results[0].Editions.Value[0].Monitored, Is.True);
        }

        [Test]
        public void should_return_empty_when_book_search_finds_no_ids()
        {
            _client.AddResponse("HardcoverBookSearch", EmptySearchJson);

            var results = _subject.SearchForNewBook("zzz nothing matches this", null);

            Assert.That(results, Is.Not.Null);
            Assert.That(results, Is.Empty);
            Assert.That(_client.Operations, Is.EqualTo(new[] { "HardcoverBookSearch" }));
        }

        [Test]
        public void should_map_books_found_by_isbn()
        {
            _client.AddResponse("HardcoverEditionsByIsbn", IsbnEditionsJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            var results = _subject.SearchByIsbn("9780441013593");

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(results[0].Title, Is.EqualTo("Dune"));
            Assert.That(_client.Operations, Is.EqualTo(new[] { "HardcoverEditionsByIsbn", "HardcoverSearchBookHydrate", "GetHardcoverAuthors" }));
        }

        [Test]
        public void should_return_empty_list_when_isbn_has_no_match()
        {
            _client.AddResponse("HardcoverEditionsByIsbn", EmptyEditionsJson);

            var results = _subject.SearchByIsbn("0000000000000");

            Assert.That(results, Is.Not.Null);
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void should_return_empty_list_when_asin_has_no_match()
        {
            _client.AddResponse("HardcoverEditionsByAsin", EmptyEditionsJson);

            var results = _subject.SearchByAsin("B0NOTAREALASIN");

            Assert.That(results, Is.Not.Null);
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void should_return_empty_without_throwing_when_goodreads_platform_has_no_mapping()
        {
            _client.AddResponse("HardcoverGoodreadsMappings", EmptyMappingsJson);

            List<Book> results = null;
            Assert.DoesNotThrow(() => results = _subject.SearchByGoodreadsBookId(3219371, true));

            Assert.That(results, Is.Not.Null);
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void should_resolve_goodreads_id_through_book_mappings()
        {
            _client.AddResponse("HardcoverGoodreadsMappings", GoodreadsMappingJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            var results = _subject.SearchByGoodreadsBookId(3219371, true);

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(results[0].AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
        }

        [Test]
        public void should_map_author_search_hits()
        {
            _client.AddResponse("HardcoverAuthorSearch", AuthorSearchJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            var results = _subject.SearchForNewAuthor("Frank Herbert");

            Assert.That(results, Has.Count.EqualTo(1));

            var author = results[0];
            Assert.That(author.ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(author.Name, Is.EqualTo("Frank Herbert"));
            Assert.That(author.CleanName, Is.Not.Null.And.Not.Empty);
            Assert.That(author.Metadata.Value.Overview, Is.EqualTo("Author of Dune."));
            Assert.That(author.Metadata.Value.Images, Has.Count.EqualTo(1));
            Assert.That(author.Metadata.Value.Images[0].CoverType, Is.EqualTo(MediaCoverTypes.Poster));

            // Consumers dereference these collections on every author refresh; discovery results
            // must seed them non-null.
            Assert.That(author.Books.Value, Is.Not.Null);
            Assert.That(author.Books.Value, Is.Empty);
            Assert.That(author.Series.Value, Is.Not.Null);
            Assert.That(author.Series.Value, Is.Empty);
        }

        [Test]
        public void should_return_authors_before_books_in_entity_search()
        {
            _client.AddResponse("HardcoverAuthorSearch", AuthorSearchJson);
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);

            var results = _subject.SearchForNewEntity("Frank Herbert");

            Assert.That(results, Has.Count.EqualTo(2));
            Assert.That(results[0], Is.InstanceOf<Author>());
            Assert.That(((Author)results[0]).ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(results[1], Is.InstanceOf<Book>());
            Assert.That(((Book)results[1]).ForeignBookId, Is.EqualTo("hc:77"));

            // The book half mirrors the retired BookInfoProxy.SearchForNewEntity shape: only the
            // monitored edition is attached, keeping the entity-search response small (review F8).
            Assert.That(((Book)results[1]).Editions.Value, Has.Count.EqualTo(1));
        }

        [Test]
        public void should_query_contributions_by_book_relationship_without_book_id()
        {
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            _subject.SearchForNewBook("Dune", null);

            // The schema's contributions table has no book_id column: the hydrate query must key
            // contributions through the book relationship and select contributable_id, not book_id
            // (review F1/F2). Asserting on the document text catches an invalid field name that a
            // canned response alone would never surface.
            var hydrateQuery = _client.QueriesByOperation["HardcoverSearchBookHydrate"];
            Assert.That(hydrateQuery, Does.Contain("contributions(where: {book: {id:"));
            Assert.That(hydrateQuery, Does.Contain("contributable_id"));
            Assert.That(hydrateQuery, Does.Contain("primary_override"));
            Assert.That(hydrateQuery, Does.Contain("contributor_role"));
            Assert.That(hydrateQuery, Does.Not.Contain("contributions(where: {book_id"));
        }

        [Test]
        public void should_skip_books_with_no_attributed_author()
        {
            _client.AddResponse("HardcoverBookSearch", SearchBook99Json);
            _client.AddResponse("HardcoverSearchBookHydrate", NoContributionsHydrateJson);

            var results = _subject.SearchForNewBook("Orphan Book", null);

            // A book with no resolvable contributor is skipped, not returned with a null Author:
            // SearchController dereferences book.Author.Value unguarded (review F3).
            Assert.That(results, Is.Not.Null);
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void should_skip_books_with_no_editions()
        {
            _client.AddResponse("HardcoverBookSearch", SearchBook6677Json);
            _client.AddResponse("HardcoverSearchBookHydrate", EditionlessBookHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            List<Book> results = null;
            Assert.DoesNotThrow(() => results = _subject.SearchForNewBook("mixed results", null, false));

            // Book 66 has an attributed author but zero edition rows: SearchController's
            // MapToResource dereferences book.Editions.Value.Single(x => x.Monitored) unguarded,
            // so one edition-less hit would 500 the whole search response (H-077). It must be
            // skipped; the valid book must survive with its monitored edition intact.
            Assert.That(results, Is.Not.Null);
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results.Select(x => x.ForeignBookId), Does.Not.Contain("hc:66"));
            Assert.That(results[0].ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(results[0].Editions.Value.Single(x => x.Monitored).ForeignEditionId, Is.EqualTo("hc:2"));
        }

        [Test]
        public void should_skip_books_with_no_editions_when_get_all_editions_is_true()
        {
            _client.AddResponse("HardcoverBookSearch", SearchBook6677Json);
            _client.AddResponse("HardcoverSearchBookHydrate", EditionlessBookHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            List<Book> results = null;
            Assert.DoesNotThrow(() => results = _subject.SearchForNewBook("mixed results", null));

            // Same rule with getAllEditions = true: the edition-less book is dropped there too,
            // and the valid book keeps all of its editions with exactly one monitored.
            Assert.That(results, Is.Not.Null);
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results.Select(x => x.ForeignBookId), Does.Not.Contain("hc:66"));
            Assert.That(results[0].ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(results[0].Editions.Value, Has.Count.EqualTo(2));
            Assert.That(results[0].Editions.Value.Single(x => x.Monitored).ForeignEditionId, Is.EqualTo("hc:2"));
        }

        [Test]
        public void should_select_primary_override_contributor_as_author()
        {
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("HardcoverSearchBookHydrate", PrimaryOverrideHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", MultiAuthorRowJson);

            var results = _subject.SearchForNewBook("Dune", null);

            // The Illustrator row carries primary_override = true and must win over the Author-role
            // row (review F4). Both contributors resolve, so a wrong pick surfaces as hc:456.
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
        }

        [Test]
        public void should_select_author_role_contributor_when_no_primary_override()
        {
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("HardcoverSearchBookHydrate", AuthorRoleHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", MultiAuthorRowJson);

            var results = _subject.SearchForNewBook("Dune", null);

            // No primary_override is set, so the Author-role contributor is chosen even though the
            // Translator row is listed first: role ranking, not row order (review F4).
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
        }

        [Test]
        public void should_attach_monitored_edition_when_default_ebook_edition_is_missing()
        {
            _client.AddResponse("HardcoverBookSearch", SearchBook88Json);
            _client.AddResponse("HardcoverSearchBookHydrate", NoDefaultEditionHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            var results = _subject.SearchForNewBook("Foundation", null, false);

            // default_ebook_edition_id is null: discovery must still attach exactly one edition —
            // the most-popular fallback — never zero, which SearchController.Single(Monitored) would
            // throw on (review F5).
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].Editions.Value, Has.Count.EqualTo(1));
            Assert.That(results[0].Editions.Value[0].ForeignEditionId, Is.EqualTo("hc:11"));
            Assert.That(results[0].Editions.Value[0].Monitored, Is.True);
        }

        [Test]
        public void should_normalise_hyphenated_isbn_before_querying()
        {
            _client.AddResponse("HardcoverEditionsByIsbn", IsbnEditionsJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);
            _client.AddResponse("GetHardcoverAuthors", AuthorRowJson);

            var results = _subject.SearchByIsbn("978-0-441-01359-3");

            // Hardcover stores ISBNs without separators: the hyphenated form must be stripped before
            // the equality query or it misses the edition (review F7).
            Assert.That(_client.VariablesByOperation["HardcoverEditionsByIsbn"], Does.Contain("9780441013593"));
            Assert.That(_client.VariablesByOperation["HardcoverEditionsByIsbn"], Does.Not.Contain("978-0-441"));
            Assert.That(results, Has.Count.EqualTo(1));
        }

        // Routes fake responses by GraphQL operation name (the "query <Name>" token in the query
        // document) and records every executed operation and its serialized variables. No network
        // and no token are involved.
        private sealed class FakeHardcoverClient : IHardcoverClient
        {
            private readonly Dictionary<string, string> _responses = new Dictionary<string, string>();

            public List<string> Operations { get; } = new List<string>();

            public Dictionary<string, string> VariablesByOperation { get; } = new Dictionary<string, string>();

            // The raw GraphQL document per operation, so tests can assert on the query text itself
            // (review F2): a canned response alone cannot catch an invalid field name or filter.
            public Dictionary<string, string> QueriesByOperation { get; } = new Dictionary<string, string>();

            public void AddResponse(string operation, string json)
            {
                _responses[operation] = json;
            }

            public Task<T> ExecuteAsync<T>(string query, object variables, CancellationToken cancellationToken = default)
                where T : class
            {
                var match = Regex.Match(query, @"query\s+(\w+)");
                var operation = match.Success ? match.Groups[1].Value : query;

                Operations.Add(operation);
                VariablesByOperation[operation] = JsonSerializer.Serialize(variables ?? new { });
                QueriesByOperation[operation] = query;

                if (!_responses.TryGetValue(operation, out var json))
                {
                    throw new InvalidOperationException($"FakeHardcoverClient has no response registered for operation {operation}");
                }

                return Task.FromResult(JsonSerializer.Deserialize<T>(json));
            }
        }
    }
}
