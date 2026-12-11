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
  ""contributions"": [{ ""author_id"": 123, ""book_id"": 77, ""contributable_type"": ""Author"" }]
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
        }

        // Routes fake responses by GraphQL operation name (the "query <Name>" token in the query
        // document) and records every executed operation and its serialized variables. No network
        // and no token are involved.
        private sealed class FakeHardcoverClient : IHardcoverClient
        {
            private readonly Dictionary<string, string> _responses = new Dictionary<string, string>();

            public List<string> Operations { get; } = new List<string>();

            public Dictionary<string, string> VariablesByOperation { get; } = new Dictionary<string, string>();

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

                if (!_responses.TryGetValue(operation, out var json))
                {
                    throw new InvalidOperationException($"FakeHardcoverClient has no response registered for operation {operation}");
                }

                return Task.FromResult(JsonSerializer.Deserialize<T>(json));
            }
        }
    }
}
