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
    ""default_ebook_edition_id"": 2,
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
    ""contributions"": [{
      ""author_id"": 123,
      ""contributable_id"": 77,
      ""primary_override"": true,
      ""contributor_role"": { ""name"": ""Author"" },
      ""author"": {
        ""id"": 123,
        ""name"": ""Frank Herbert"",
        ""bio"": ""Author of Dune."",
        ""image"": { ""url"": ""https://img.hardcover.app/authors/123.jpg"" }
      }
    }]
  }]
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
        private const string SearchBook702159Json = @"{ ""search"": { ""ids"": [702159], ""error"": null } }";

        // Book 702159 carries an out-of-range edition release_date ("20011-04-19") and a malformed
        // author born_date ("not-a-date") alongside valid dates on the book, sibling edition, and
        // author death_date. Hydration must retain the book, both editions, and the contributor,
        // turning only the unparseable date strings into null.
        private const string MalformedDateHydrateJson = @"{
  ""books"": [{
    ""id"": 702159,
    ""title"": ""A Game of Thrones"",
    ""release_date"": ""1996-08-06"",
    ""rating"": 4.4,
    ""ratings_count"": 500,
    ""default_ebook_edition_id"": 32999805,
    ""editions"": [
      {
        ""id"": 32999804,
        ""book_id"": 702159,
        ""title"": ""Le cronache del ghiaccio e del fuoco, Vol. 1"",
        ""release_date"": ""20011-04-19"",
        ""edition_format"": ""Paperback"",
        ""users_count"": 10
      },
      {
        ""id"": 32999805,
        ""book_id"": 702159,
        ""title"": ""A Game of Thrones"",
        ""release_date"": ""2004-12-01T00:00:00Z"",
        ""edition_format"": ""Ebook"",
        ""users_count"": 200
      }
    ],
    ""contributions"": [{
      ""author_id"": 202,
      ""contributable_id"": 702159,
      ""primary_override"": true,
      ""contributor_role"": { ""name"": ""Author"" },
      ""author"": {
        ""id"": 202,
        ""name"": ""George R. R. Martin"",
        ""bio"": ""Author of A Song of Ice and Fire."",
        ""born_date"": ""not-a-date"",
        ""death_date"": ""2020-01-15T12:30:00Z""
      }
    }]
  }]
}";

        // Book 88 names no default ebook edition: discovery must still attach exactly one (the
        // monitored fallback), never zero editions.
        private const string NoDefaultEditionHydrateJson = @"{
  ""books"": [{
    ""id"": 88,
    ""title"": ""Foundation"",
    ""release_date"": ""1951-05-01"",
    ""rating"": 4.2,
    ""ratings_count"": 50,
    ""default_ebook_edition_id"": null,
    ""editions"": [
      { ""id"": 10, ""book_id"": 88, ""title"": ""Foundation Paperback"", ""edition_format"": ""Paperback"", ""users_count"": 50 },
      { ""id"": 11, ""book_id"": 88, ""title"": ""Foundation Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 80 }
    ],
    ""contributions"": [{
      ""author_id"": 123,
      ""contributable_id"": 88,
      ""contributor_role"": { ""name"": ""Author"" },
      ""author"": {
        ""id"": 123,
        ""name"": ""Frank Herbert"",
        ""bio"": ""Author of Dune."",
        ""image"": { ""url"": ""https://img.hardcover.app/authors/123.jpg"" }
      }
    }]
  }]
}";

        // A book with no contributions at all: discovery must skip it rather than return a Book with
        // a null Author, which the API consumer dereferences unguarded.
        private const string NoContributionsHydrateJson = @"{
  ""books"": [{
    ""id"": 99,
    ""title"": ""Orphan Book"",
    ""release_date"": ""2000-01-01"",
    ""rating"": 3.0,
    ""ratings_count"": 10,
    ""default_ebook_edition_id"": 1,
    ""editions"": [
      { ""id"": 1, ""book_id"": 99, ""title"": ""Orphan Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 5 }
    ],
    ""contributions"": []
  }]
}";

        // A book whose chosen contribution carries no nested author row: discovery must skip it.
        private const string MissingAuthorRowHydrateJson = @"{
  ""books"": [{
    ""id"": 99,
    ""title"": ""Orphan Book"",
    ""release_date"": ""2000-01-01"",
    ""rating"": 3.0,
    ""ratings_count"": 10,
    ""default_ebook_edition_id"": 1,
    ""editions"": [
      { ""id"": 1, ""book_id"": 99, ""title"": ""Orphan Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 5 }
    ],
    ""contributions"": [{
      ""author_id"": 123,
      ""contributable_id"": 99,
      ""primary_override"": true,
      ""contributor_role"": { ""name"": ""Author"" },
      ""author"": null
    }]
  }]
}";

        // Book 66 has a resolvable author but zero edition rows: discovery must skip it rather
        // than return a Book with no editions, which the API consumer dereferences via
        // Editions.Value.Single(x => x.Monitored) unguarded.
        private const string SearchBook6677Json = @"{ ""search"": { ""ids"": [66, 77], ""error"": null } }";
        private const string EditionlessBookHydrateJson = @"{
  ""books"": [
    {
      ""id"": 66,
      ""title"": ""Editionless Ghost"",
      ""release_date"": ""1999-01-01"",
      ""rating"": 2.0,
      ""ratings_count"": 5,
      ""default_ebook_edition_id"": null,
      ""editions"": [],
      ""contributions"": [{
        ""author_id"": 123,
        ""contributable_id"": 66,
        ""contributor_role"": { ""name"": ""Author"" },
        ""author"": {
          ""id"": 123,
          ""name"": ""Frank Herbert"",
          ""bio"": ""Author of Dune."",
          ""image"": { ""url"": ""https://img.hardcover.app/authors/123.jpg"" }
        }
      }]
    },
    {
      ""id"": 77,
      ""title"": ""Dune"",
      ""release_date"": ""1965-08-01"",
      ""rating"": 4.4,
      ""ratings_count"": 120,
      ""default_ebook_edition_id"": 2,
      ""editions"": [
        { ""id"": 1, ""book_id"": 77, ""title"": ""Dune Paperback"", ""edition_format"": ""Paperback"", ""users_count"": 100 },
        { ""id"": 2, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 200 }
      ],
      ""contributions"": [{
        ""author_id"": 123,
        ""contributable_id"": 77,
        ""primary_override"": true,
        ""contributor_role"": { ""name"": ""Author"" },
        ""author"": {
          ""id"": 123,
          ""name"": ""Frank Herbert"",
          ""bio"": ""Author of Dune."",
          ""image"": { ""url"": ""https://img.hardcover.app/authors/123.jpg"" }
        }
      }]
    }
  ]
}";

        // Book 77 with two contributors: the Illustrator row carries primary_override = true while
        // the Author-role row does not. The explicit override must win.
        private const string PrimaryOverrideHydrateJson = @"{
  ""books"": [{
    ""id"": 77,
    ""title"": ""Dune"",
    ""release_date"": ""1965-08-01"",
    ""rating"": 4.4,
    ""ratings_count"": 120,
    ""default_ebook_edition_id"": 2,
    ""editions"": [
      { ""id"": 2, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 200 }
    ],
    ""contributions"": [
      {
        ""author_id"": 456,
        ""contributable_id"": 77,
        ""primary_override"": false,
        ""contributor_role"": { ""name"": ""Author"" },
        ""author"": {
          ""id"": 456,
          ""name"": ""Alternate Contributor"",
          ""bio"": ""Not the primary author.""
        }
      },
      {
        ""author_id"": 123,
        ""contributable_id"": 77,
        ""primary_override"": true,
        ""contributor_role"": { ""name"": ""Illustrator"" },
        ""author"": {
          ""id"": 123,
          ""name"": ""Frank Herbert"",
          ""bio"": ""Author of Dune."",
          ""image"": { ""url"": ""https://img.hardcover.app/authors/123.jpg"" }
        }
      }
    ]
  }]
}";

        // Book 77 with two contributors and no primary_override: the Author-role row is listed
        // second, so role ranking (not row order) must pick it over the Translator.
        private const string AuthorRoleHydrateJson = @"{
  ""books"": [{
    ""id"": 77,
    ""title"": ""Dune"",
    ""release_date"": ""1965-08-01"",
    ""rating"": 4.4,
    ""ratings_count"": 120,
    ""default_ebook_edition_id"": 2,
    ""editions"": [
      { ""id"": 2, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 200 }
    ],
    ""contributions"": [
      {
        ""author_id"": 456,
        ""contributable_id"": 77,
        ""primary_override"": false,
        ""contributor_role"": { ""name"": ""Translator"" },
        ""author"": {
          ""id"": 456,
          ""name"": ""Alternate Contributor"",
          ""bio"": ""Not the primary author.""
        }
      },
      {
        ""author_id"": 123,
        ""contributable_id"": 77,
        ""primary_override"": false,
        ""contributor_role"": { ""name"": ""Author"" },
        ""author"": {
          ""id"": 123,
          ""name"": ""Frank Herbert"",
          ""bio"": ""Author of Dune."",
          ""image"": { ""url"": ""https://img.hardcover.app/authors/123.jpg"" }
        }
      }
    ]
  }]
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
            Assert.That(_client.Operations, Is.EqualTo(new[] { "HardcoverBookSearch", "HardcoverSearchBookHydrate" }));
        }

        [Test]
        public void should_attach_only_the_default_ebook_edition_when_get_all_editions_is_false()
        {
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);

            var results = _subject.SearchForNewBook("Dune", null, false);

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].Editions.Value, Has.Count.EqualTo(1));
            Assert.That(results[0].Editions.Value[0].ForeignEditionId, Is.EqualTo("hc:2"));
            Assert.That(results[0].Editions.Value[0].Monitored, Is.True);
            Assert.That(_client.Operations, Is.EqualTo(new[] { "HardcoverBookSearch", "HardcoverSearchBookHydrate" }));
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

            var results = _subject.SearchByIsbn("9780441013593");

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(results[0].Title, Is.EqualTo("Dune"));
            Assert.That(_client.Operations, Is.EqualTo(new[] { "HardcoverEditionsByIsbn", "HardcoverSearchBookHydrate" }));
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

            var results = _subject.SearchByGoodreadsBookId(3219371, true);

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(results[0].AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(_client.Operations, Is.EqualTo(new[] { "HardcoverGoodreadsMappings", "HardcoverSearchBookHydrate" }));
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

            var book = (Book)results[1];
            Assert.That(book.ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(book.AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));

            // The book half carries only the monitored edition, keeping the entity-search response
            // small.
            Assert.That(book.Editions.Value, Has.Count.EqualTo(1));
            Assert.That(book.Editions.Value[0].ForeignEditionId, Is.EqualTo("hc:2"));
            Assert.That(book.Editions.Value[0].Monitored, Is.True);
            Assert.That(_client.Operations, Is.EqualTo(new[]
            {
                "HardcoverAuthorSearch",
                "GetHardcoverAuthors",
                "HardcoverBookSearch",
                "HardcoverSearchBookHydrate"
            }));
        }

        [Test]
        public void should_skip_author_search_in_book_only_entity_search()
        {
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);

            var results = _subject.SearchForNewEntity("Dune", bookOnly: true);

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0], Is.InstanceOf<Book>());

            var book = (Book)results[0];
            Assert.That(book.ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(book.AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(book.Editions.Value, Has.Count.EqualTo(1));
            Assert.That(book.Editions.Value[0].ForeignEditionId, Is.EqualTo("hc:2"));
            Assert.That(book.Editions.Value[0].Monitored, Is.True);
            Assert.That(_client.Operations, Is.EqualTo(new[] { "HardcoverBookSearch", "HardcoverSearchBookHydrate" }));
            Assert.That(_client.Operations, Does.Not.Contain("HardcoverAuthorSearch"));
            Assert.That(_client.Operations, Does.Not.Contain("GetHardcoverAuthors"));
        }

        [TestCase(null, false)]
        [TestCase("", false)]
        [TestCase("   ", false)]
        [TestCase(null, true)]
        [TestCase("", true)]
        [TestCase("   ", true)]
        public void should_return_empty_with_no_upstream_calls_for_blank_entity_search(string term, bool bookOnly)
        {
            var results = _subject.SearchForNewEntity(term, bookOnly);

            Assert.That(results, Is.Not.Null);
            Assert.That(results, Is.Empty);
            Assert.That(_client.Operations, Is.Empty);
        }

        [Test]
        public void should_use_single_root_nested_hydrate_query()
        {
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("HardcoverSearchBookHydrate", BookHydrateJson);

            _subject.SearchForNewBook("Dune", null);

            var hydrateQuery = _client.QueriesByOperation["HardcoverSearchBookHydrate"];
            var topLevelRootFields = ExtractTopLevelRootFields(hydrateQuery);

            Assert.That(topLevelRootFields, Is.EqualTo(new[] { "books" }));
            Assert.That(hydrateQuery, Does.Contain("books(where: {id: {_in: $ids}})"));
            Assert.That(hydrateQuery, Does.Contain("editions {"));
            Assert.That(hydrateQuery, Does.Contain("contributions {"));
            Assert.That(hydrateQuery, Does.Contain("contributable_id"));
            Assert.That(hydrateQuery, Does.Contain("primary_override"));
            Assert.That(hydrateQuery, Does.Contain("contributor_role"));
            Assert.That(hydrateQuery, Does.Not.Contain("editions(where:"));
            Assert.That(hydrateQuery, Does.Not.Contain("contributions(where:"));

            var contributionsIndex = hydrateQuery.IndexOf("contributions {", StringComparison.Ordinal);
            var authorIndex = hydrateQuery.IndexOf("author {", contributionsIndex, StringComparison.Ordinal);
            Assert.That(contributionsIndex, Is.GreaterThan(0));
            Assert.That(authorIndex, Is.GreaterThan(contributionsIndex));
            Assert.That(hydrateQuery.Substring(authorIndex), Does.Contain("name_personal"));

            var booksIndex = hydrateQuery.IndexOf("books(where: {id: {_in: $ids}})", StringComparison.Ordinal);
            Assert.That(booksIndex, Is.GreaterThan(0));

            var booksBlock = ExtractFieldBraceBlock(hydrateQuery, "books(where: {id: {_in: $ids}})", booksIndex);
            Assert.That(booksBlock, Is.Not.Null);
            Assert.That(booksBlock, Does.Contain("editions {"));
            Assert.That(booksBlock, Does.Contain("contributions {"));

            var contributionsBlock = ExtractFieldBraceBlock(booksBlock, "contributions", 0);
            Assert.That(contributionsBlock, Is.Not.Null);
            Assert.That(contributionsBlock, Does.Contain("contributable_id"));
            Assert.That(contributionsBlock, Does.Contain("author_id"));
            Assert.That(contributionsBlock, Does.Contain("primary_override"));
            Assert.That(contributionsBlock, Does.Contain("contributor_role"));
            Assert.That(contributionsBlock, Does.Contain("author {"));

            var authorBlock = ExtractFieldBraceBlock(contributionsBlock, "author", 0);
            Assert.That(authorBlock, Is.Not.Null);
            Assert.That(authorBlock, Does.Match(@"\bid\b"));
            Assert.That(authorBlock, Does.Match(@"\bname\b"));
            Assert.That(authorBlock, Does.Match(@"\bname_personal\b"));
        }

        [Test]
        public void should_skip_books_with_no_attributed_author()
        {
            _client.AddResponse("HardcoverBookSearch", SearchBook99Json);
            _client.AddResponse("HardcoverSearchBookHydrate", NoContributionsHydrateJson);

            var results = _subject.SearchForNewBook("Orphan Book", null);

            // A book with no resolvable contributor is skipped, not returned with a null Author:
            // SearchController dereferences book.Author.Value unguarded.
            Assert.That(results, Is.Not.Null);
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void should_skip_books_when_primary_contribution_has_no_author_row()
        {
            _client.AddResponse("HardcoverBookSearch", SearchBook99Json);
            _client.AddResponse("HardcoverSearchBookHydrate", MissingAuthorRowHydrateJson);

            var results = _subject.SearchForNewBook("Orphan Book", null);

            Assert.That(results, Is.Not.Null);
            Assert.That(results, Is.Empty);
        }

        [Test]
        public void should_skip_books_with_no_editions()
        {
            _client.AddResponse("HardcoverBookSearch", SearchBook6677Json);
            _client.AddResponse("HardcoverSearchBookHydrate", EditionlessBookHydrateJson);

            List<Book> results = null;
            Assert.DoesNotThrow(() => results = _subject.SearchForNewBook("mixed results", null, false));

            // Book 66 has an attributed author but zero edition rows: SearchController's
            // MapToResource dereferences book.Editions.Value.Single(x => x.Monitored) unguarded,
            // so one edition-less hit would 500 the whole search response. It must be skipped;
            // the valid book must survive with its monitored edition intact.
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

            var results = _subject.SearchForNewBook("Dune", null);

            // The Illustrator row carries primary_override = true and must win over the Author-role
            // row. Both contributors resolve, so a wrong pick surfaces as hc:456.
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
        }

        [Test]
        public void should_select_author_role_contributor_when_no_primary_override()
        {
            _client.AddResponse("HardcoverBookSearch", BookSearchJson);
            _client.AddResponse("HardcoverSearchBookHydrate", AuthorRoleHydrateJson);

            var results = _subject.SearchForNewBook("Dune", null);

            // No primary_override is set, so the Author-role contributor is chosen even though the
            // Translator row is listed first: role ranking, not row order.
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
        }

        [Test]
        public void should_attach_monitored_edition_when_default_ebook_edition_is_missing()
        {
            _client.AddResponse("HardcoverBookSearch", SearchBook88Json);
            _client.AddResponse("HardcoverSearchBookHydrate", NoDefaultEditionHydrateJson);

            var results = _subject.SearchForNewBook("Foundation", null, false);

            // default_ebook_edition_id is null: discovery must still attach exactly one edition —
            // the most-popular fallback — never zero, which SearchController.Single(Monitored) would
            // throw on.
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

            var results = _subject.SearchByIsbn("978-0-441-01359-3");

            // Hardcover stores ISBNs without separators: the hyphenated form must be stripped before
            // the equality query or it misses the edition.
            Assert.That(_client.VariablesByOperation["HardcoverEditionsByIsbn"], Does.Contain("9780441013593"));
            Assert.That(_client.VariablesByOperation["HardcoverEditionsByIsbn"], Does.Not.Contain("978-0-441"));
            Assert.That(results, Has.Count.EqualTo(1));
        }

        [Test]
        public void should_retain_book_editions_and_author_when_hydration_contains_malformed_dates()
        {
            _client.AddResponse("HardcoverBookSearch", SearchBook702159Json);
            _client.AddResponse("HardcoverSearchBookHydrate", MalformedDateHydrateJson);

            var results = _subject.SearchForNewBook("A Game of Thrones", null);

            Assert.That(results, Has.Count.EqualTo(1));

            var book = results[0];
            Assert.That(book.ForeignBookId, Is.EqualTo("hc:702159"));
            Assert.That(book.Title, Is.EqualTo("A Game of Thrones"));
            Assert.That(book.ReleaseDate, Is.EqualTo(new DateTime(1996, 8, 6)));
            Assert.That(book.Editions.Value, Has.Count.EqualTo(2));

            var badDateEdition = book.Editions.Value.Single(x => x.ForeignEditionId == "hc:32999804");
            Assert.That(badDateEdition.Title, Is.EqualTo("Le cronache del ghiaccio e del fuoco, Vol. 1"));
            Assert.That(badDateEdition.ReleaseDate, Is.Null);

            var siblingEdition = book.Editions.Value.Single(x => x.ForeignEditionId == "hc:32999805");
            Assert.That(siblingEdition.ReleaseDate, Is.EqualTo(new DateTime(2004, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
            Assert.That(siblingEdition.ReleaseDate.Value.Kind, Is.EqualTo(DateTimeKind.Utc));

            Assert.That(book.AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:202"));
            Assert.That(book.AuthorMetadata.Value.Name, Is.EqualTo("George R. R. Martin"));
            Assert.That(book.AuthorMetadata.Value.Born, Is.Null);
            Assert.That(book.AuthorMetadata.Value.Died, Is.EqualTo(new DateTime(2020, 1, 15, 12, 30, 0, DateTimeKind.Utc)));
            Assert.That(book.AuthorMetadata.Value.Died.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(book.Author.Value.Metadata.Value, Is.SameAs(book.AuthorMetadata.Value));
        }

        private static List<string> ExtractTopLevelRootFields(string query)
        {
            var rootFields = new List<string>();
            var braceDepth = 0;
            var parenDepth = 0;
            var inString = false;
            var i = 0;

            while (i < query.Length)
            {
                var c = query[i];

                if (inString)
                {
                    if (c == '\\' && i + 1 < query.Length)
                    {
                        i += 2;
                        continue;
                    }

                    if (c == '"')
                    {
                        inString = false;
                    }

                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    i++;
                    continue;
                }

                if (c == '(')
                {
                    parenDepth++;
                    i++;
                    continue;
                }

                if (c == ')')
                {
                    parenDepth--;
                    i++;
                    continue;
                }

                if (parenDepth > 0)
                {
                    i++;
                    continue;
                }

                if (c == '{')
                {
                    braceDepth++;
                    i++;
                    continue;
                }

                if (c == '}')
                {
                    braceDepth--;
                    i++;
                    continue;
                }

                if (braceDepth == 1 && (char.IsLetter(c) || c == '_'))
                {
                    var start = i;
                    while (i < query.Length && (char.IsLetterOrDigit(query[i]) || query[i] == '_'))
                    {
                        i++;
                    }

                    rootFields.Add(query.Substring(start, i - start));
                    continue;
                }

                i++;
            }

            return rootFields;
        }

        // Returns the inner contents of a named field's "{ ... }" selection block at the current
        // brace level starting at startIndex, respecting string literals and optional "(...)"
        // argument lists. Returns null if no matching field block is found.
        private static string ExtractFieldBraceBlock(string query, string fieldName, int startIndex = 0)
        {
            if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(fieldName) || startIndex < 0 || startIndex >= query.Length)
            {
                return null;
            }

            var braceDepth = 0;
            var parenDepth = 0;
            var inString = false;
            var i = startIndex;

            while (i < query.Length)
            {
                var c = query[i];

                if (inString)
                {
                    if (c == '\\' && i + 1 < query.Length)
                    {
                        i += 2;
                        continue;
                    }

                    if (c == '"')
                    {
                        inString = false;
                    }

                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    i++;
                    continue;
                }

                if (braceDepth == 0 && parenDepth == 0 && MatchesFieldAt(query, i, fieldName))
                {
                    var j = SkipWhitespace(query, i + fieldName.Length);

                    if (j < query.Length && query[j] == '(')
                    {
                        j = SkipBalancedParens(query, j);
                        if (j < 0)
                        {
                            return null;
                        }

                        j = SkipWhitespace(query, j);
                    }

                    if (j < query.Length && query[j] == '{')
                    {
                        return ReadBalancedBraceContents(query, j);
                    }
                }

                if (c == '(')
                {
                    parenDepth++;
                    i++;
                    continue;
                }

                if (c == ')')
                {
                    if (parenDepth > 0)
                    {
                        parenDepth--;
                    }

                    i++;
                    continue;
                }

                if (parenDepth > 0)
                {
                    i++;
                    continue;
                }

                if (c == '{')
                {
                    braceDepth++;
                    i++;
                    continue;
                }

                if (c == '}')
                {
                    braceDepth--;
                    if (braceDepth < 0)
                    {
                        return null;
                    }

                    i++;
                    continue;
                }

                i++;
            }

            return null;
        }

        private static bool IsGraphQlIdentifierChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }

        private static bool MatchesFieldAt(string query, int index, string fieldName)
        {
            if (index + fieldName.Length > query.Length)
            {
                return false;
            }

            if (string.Compare(query, index, fieldName, 0, fieldName.Length, StringComparison.Ordinal) != 0)
            {
                return false;
            }

            if (IsGraphQlIdentifierChar(fieldName[0]) && index > 0 && IsGraphQlIdentifierChar(query[index - 1]))
            {
                return false;
            }

            var end = index + fieldName.Length;
            if (IsGraphQlIdentifierChar(fieldName[fieldName.Length - 1]) && end < query.Length && IsGraphQlIdentifierChar(query[end]))
            {
                return false;
            }

            return true;
        }

        private static int SkipWhitespace(string query, int index)
        {
            while (index < query.Length && char.IsWhiteSpace(query[index]))
            {
                index++;
            }

            return index;
        }

        private static int SkipBalancedParens(string query, int openParenIndex)
        {
            var depth = 0;
            var inString = false;
            var i = openParenIndex;

            while (i < query.Length)
            {
                var c = query[i];

                if (inString)
                {
                    if (c == '\\' && i + 1 < query.Length)
                    {
                        i += 2;
                        continue;
                    }

                    if (c == '"')
                    {
                        inString = false;
                    }

                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    i++;
                    continue;
                }

                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i + 1;
                    }
                }

                i++;
            }

            return -1;
        }

        private static string ReadBalancedBraceContents(string query, int openBraceIndex)
        {
            var depth = 0;
            var inString = false;
            var i = openBraceIndex;

            while (i < query.Length)
            {
                var c = query[i];

                if (inString)
                {
                    if (c == '\\' && i + 1 < query.Length)
                    {
                        i += 2;
                        continue;
                    }

                    if (c == '"')
                    {
                        inString = false;
                    }

                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    i++;
                    continue;
                }

                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return query.Substring(openBraceIndex + 1, i - openBraceIndex - 1);
                    }
                }

                i++;
            }

            return null;
        }

        // Routes fake responses by GraphQL operation name (the "query <Name>" token in the query
        // document) and records every executed operation and its serialized variables. No network
        // and no token are involved.
        private sealed class FakeHardcoverClient : IHardcoverClient
        {
            private readonly Dictionary<string, string> _responses = new Dictionary<string, string>();

            public List<string> Operations { get; } = new List<string>();

            public Dictionary<string, string> VariablesByOperation { get; } = new Dictionary<string, string>();

            // The raw GraphQL document per operation, so tests can assert on the query text itself:
            // a canned response alone cannot catch an invalid field name or filter.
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
