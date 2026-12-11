using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MediaCover;
using NzbDrone.Core.MetadataSource.Hardcover;

namespace NzbDrone.Core.Test.MetadataSource.Hardcover
{
    [TestFixture]
    public class HardcoverInfoFixture
    {
        private const string AuthorJson = @"{
  ""authors"": [{
    ""id"": 123,
    ""name"": ""Frank Herbert"",
    ""name_personal"": ""Herbert, Frank"",
    ""bio"": ""Author of Dune."",
    ""image"": { ""url"": ""https://img.hardcover.app/authors/123.jpg"" },
    ""born_date"": ""1920-10-08"",
    ""death_date"": ""1986-02-11""
  }]
}";

        private const string AuthorContributionsJson = @"{
  ""contributions"": [{ ""author_id"": 123, ""book_id"": 77, ""contributable_type"": ""Author"" }]
}";

        private const string AuthorBooksJson = @"{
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
    { ""id"": 2, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 200 }
  ],
  ""book_series"": [{
    ""book_id"": 77,
    ""series_id"": 5,
    ""position"": 2.5,
    ""series"": {
      ""id"": 5,
      ""name"": ""Dune Chronicles"",
      ""description"": ""The Dune series."",
      ""books_count"": 6,
      ""is_completed"": true,
      ""author_id"": 123
    }
  }]
}";

        private FakeHardcoverClient _client;
        private HardcoverProxy _subject;

        [SetUp]
        public void Setup()
        {
            _client = new FakeHardcoverClient();
            _subject = new HardcoverProxy(_client);
        }

        [Test]
        public void get_author_info_maps_author_fields_with_books_and_series()
        {
            _client.SetTable("authors", AuthorJson);
            _client.SetTable("author_contributions", AuthorContributionsJson);
            _client.SetTable("author_books", AuthorBooksJson);

            var result = _subject.GetAuthorInfo("hc:123");

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Metadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(result.Metadata.Value.Name, Is.EqualTo("Frank Herbert"));
            Assert.That(result.Metadata.Value.Overview, Is.EqualTo("Author of Dune."));
            Assert.That(result.Metadata.Value.Born, Is.EqualTo(new DateTime(1920, 10, 8)));
            Assert.That(result.Metadata.Value.Died, Is.EqualTo(new DateTime(1986, 2, 11)));
            Assert.That(result.Metadata.Value.Images, Has.Count.EqualTo(1));
            Assert.That(result.Metadata.Value.Images[0].Url, Is.EqualTo("https://img.hardcover.app/authors/123.jpg"));
            Assert.That(result.Metadata.Value.Images[0].CoverType, Is.EqualTo(MediaCoverTypes.Poster));
            Assert.That(result.CleanName, Is.Not.Null.And.Not.Empty);

            // Regression (review-001 critical): MetadataProfileService.FilterBooks dereferences
            // input.Books.Value and input.Series.Value on every author refresh; both must be
            // populated, never null.
            Assert.That(result.Books.Value, Is.Not.Null);
            Assert.That(result.Books.Value, Has.Count.EqualTo(1));

            var book = result.Books.Value[0];
            Assert.That(book.ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(book.Title, Is.EqualTo("Dune"));
            Assert.That(book.AuthorMetadata.Value, Is.SameAs(result.Metadata.Value));
            Assert.That(book.Editions.Value, Has.Count.EqualTo(2));
            Assert.That(book.Editions.Value.Count(x => x.Monitored), Is.EqualTo(1));
            Assert.That(book.Editions.Value.Single(x => x.Monitored).ForeignEditionId, Is.EqualTo("hc:2"));

            Assert.That(result.Series.Value, Is.Not.Null);
            Assert.That(result.Series.Value, Has.Count.EqualTo(1));

            var series = result.Series.Value[0];
            Assert.That(series.ForeignSeriesId, Is.EqualTo("hc:5"));
            Assert.That(series.Title, Is.EqualTo("Dune Chronicles"));
            Assert.That(series.LinkItems.Value, Has.Count.EqualTo(1));

            var link = series.LinkItems.Value[0];
            Assert.That(link.IsPrimary, Is.True);
            Assert.That(link.Position, Is.EqualTo("2.5"));
            Assert.That(link.Book.Value, Is.SameAs(book));
            Assert.That(book.SeriesLinks.Value, Has.Count.EqualTo(1));
            Assert.That(book.SeriesLinks.Value[0], Is.SameAs(link));

            Assert.That(_client.Operations, Is.EqualTo(new[] { "GetHardcoverAuthor", "GetHardcoverAuthorContributions", "GetHardcoverAuthorBooks" }));
        }

        [Test]
        public void get_author_info_without_books_returns_empty_collections()
        {
            _client.SetTable("authors", AuthorJson);
            _client.SetTable("author_contributions", @"{ ""contributions"": [] }");

            var result = _subject.GetAuthorInfo("hc:123");

            Assert.That(result.Metadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(result.Books.Value, Is.Not.Null);
            Assert.That(result.Books.Value, Is.Empty);
            Assert.That(result.Series.Value, Is.Not.Null);
            Assert.That(result.Series.Value, Is.Empty);
            Assert.That(_client.Operations, Is.EqualTo(new[] { "GetHardcoverAuthor", "GetHardcoverAuthorContributions" }));
        }

        [Test]
        public void get_author_info_with_legacy_id_throws_author_not_found()
        {
            var exception = Assert.Throws<AuthorNotFoundException>(() => _subject.GetAuthorInfo("456"));

            Assert.That(exception, Is.Not.Null);
            Assert.That(exception.ForeignAuthorId, Is.EqualTo("456"));
            Assert.That(_client.Calls, Is.Empty);
        }

        [Test]
        public void get_author_info_with_missing_row_throws_author_not_found()
        {
            _client.SetTable("authors", @"{ ""authors"": [] }");

            var exception = Assert.Throws<AuthorNotFoundException>(() => _subject.GetAuthorInfo("hc:999"));

            Assert.That(exception, Is.Not.Null);
            Assert.That(exception.ForeignAuthorId, Is.EqualTo("hc:999"));
            Assert.That(_client.Calls, Has.Count.EqualTo(1));
        }

        [Test]
        public void get_author_info_caches_author_row_when_use_cache()
        {
            _client.SetTable("authors", AuthorJson);
            _client.SetTable("author_contributions", AuthorContributionsJson);
            _client.SetTable("author_books", AuthorBooksJson);

            _subject.GetAuthorInfo("hc:123");
            Assert.That(_client.Operations, Has.Count.EqualTo(3));

            // useCache = true: the author row comes from the cache, so only the contributions
            // and batched book queries are issued again.
            _subject.GetAuthorInfo("hc:123");
            Assert.That(_client.Operations.Skip(3), Is.EquivalentTo(new[] { "GetHardcoverAuthorContributions", "GetHardcoverAuthorBooks" }));
            Assert.That(_client.Operations.Skip(3), Has.None.EqualTo("GetHardcoverAuthor"));

            // useCache = false: the author row is re-fetched.
            _subject.GetAuthorInfo("hc:123", useCache: false);
            Assert.That(_client.Operations.Skip(5), Does.Contain("GetHardcoverAuthor"));
        }

        [Test]
        public void get_book_info_maps_book_editions_series_and_contributors()
        {
            _client.SetTable("book_detail", @"{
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
    { ""id"": 2, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 200 }
  ],
  ""book_series"": [{
    ""book_id"": 77,
    ""series_id"": 5,
    ""position"": 2.5,
    ""series"": {
      ""id"": 5,
      ""name"": ""Dune Chronicles"",
      ""description"": ""The Dune series."",
      ""books_count"": 6,
      ""is_completed"": true,
      ""author_id"": 123
    }
  }],
  ""contributions"": [{
    ""author_id"": 123,
    ""book_id"": 77,
    ""contributable_type"": ""Author""
  }]
}");
            _client.SetTable("authors", AuthorJson);

            var result = _subject.GetBookInfo("hc:77");

            // Regression (review-001 high): Item1 is the primary contributor's foreign author id,
            // not the book id. RefreshBookService passes Item1 to GetAuthorInfo and AddBookService
            // matches Item3 on Item1.
            Assert.That(result.Item1, Is.EqualTo("hc:123"));

            var book = result.Item2;
            Assert.That(book.ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(book.Title, Is.EqualTo("Dune"));
            Assert.That(book.ReleaseDate, Is.EqualTo(new DateTime(1965, 8, 1)));
            Assert.That(book.Ratings.Votes, Is.EqualTo(120));
            Assert.That(book.Ratings.Value, Is.EqualTo(4.4m).Within(0.001m));

            Assert.That(book.Editions.Value, Has.Count.EqualTo(2));
            Assert.That(book.Editions.Value.Count(x => x.Monitored), Is.EqualTo(1));

            var paperback = book.Editions.Value.Single(x => x.ForeignEditionId == "hc:1");
            Assert.That(paperback.Title, Is.EqualTo("Dune Paperback"));
            Assert.That(paperback.Isbn13, Is.EqualTo("9780441013593"));
            Assert.That(paperback.Asin, Is.EqualTo("B000011JLX"));
            Assert.That(paperback.PageCount, Is.EqualTo(412));
            Assert.That(paperback.Publisher, Is.EqualTo("Chilton"));
            Assert.That(paperback.Language, Is.EqualTo("en"));
            Assert.That(paperback.Format, Is.EqualTo("Paperback"));
            Assert.That(paperback.ReleaseDate, Is.EqualTo(new DateTime(2004, 12, 1)));
            Assert.That(paperback.Monitored, Is.False);
            Assert.That(paperback.Images, Has.Count.EqualTo(1));
            Assert.That(paperback.Images[0].CoverType, Is.EqualTo(MediaCoverTypes.Cover));

            var ebook = book.Editions.Value.Single(x => x.ForeignEditionId == "hc:2");
            Assert.That(ebook.Monitored, Is.True);

            Assert.That(book.SeriesLinks.Value, Has.Count.EqualTo(1));

            var link = book.SeriesLinks.Value[0];
            Assert.That(link.Position, Is.EqualTo("2.5"));

            // Regression (review-001 medium): IsPrimary must be set, or SkipSeriesSecondary
            // profiles drop every series book.
            Assert.That(link.IsPrimary, Is.True);

            Assert.That(link.Series.Value.ForeignSeriesId, Is.EqualTo("hc:5"));
            Assert.That(link.Series.Value.Title, Is.EqualTo("Dune Chronicles"));
            Assert.That(link.Series.Value.Description, Is.EqualTo("The Dune series."));
            Assert.That(link.Series.Value.WorkCount, Is.EqualTo(6));
            Assert.That(link.Book.Value.Title, Is.EqualTo("Dune"));

            Assert.That(result.Item3, Has.Count.EqualTo(1));
            Assert.That(result.Item3[0].ForeignAuthorId, Is.EqualTo(result.Item1));
            Assert.That(result.Item3[0].Name, Is.EqualTo("Frank Herbert"));
            Assert.That(result.Item3[0].Overview, Is.EqualTo("Author of Dune."));

            // Regression (review-001 medium): consumers dereference book.AuthorMetadata directly;
            // it must be the same instance that appears in Item3.
            Assert.That(book.AuthorMetadata.Value, Is.SameAs(result.Item3[0]));
            Assert.That(book.Author.Value.Metadata.Value, Is.SameAs(result.Item3[0]));

            Assert.That(_client.Operations, Is.EqualTo(new[] { "GetHardcoverBookDetail", "GetHardcoverAuthors" }));
        }

        [Test]
        public void get_book_info_item1_is_primary_contributor_and_item3_contains_it()
        {
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""default_ebook_edition_id"": 1 }],
  ""editions"": [{ ""id"": 1, ""book_id"": 77, ""title"": ""Dune Ebook"", ""users_count"": 10 }],
  ""book_series"": [],
  ""contributions"": [
    { ""author_id"": 456, ""book_id"": 77, ""contributable_type"": ""Illustrator"" },
    { ""author_id"": 123, ""book_id"": 77, ""contributable_type"": ""Author"" }
  ]
}");
            _client.SetTable("authors", @"{
  ""authors"": [
    { ""id"": 456, ""name"": ""Illustrator Person"" },
    { ""id"": 123, ""name"": ""Frank Herbert"" }
  ]
}");

            var result = _subject.GetBookInfo("hc:77");

            // Documented primary-contributor rule: an explicitly author-typed contribution wins
            // over response order.
            Assert.That(result.Item1, Is.EqualTo("hc:123"));
            Assert.That(result.Item3, Has.Count.EqualTo(2));
            Assert.That(result.Item3.Any(x => x.ForeignAuthorId == result.Item1), Is.True);
            Assert.That(result.Item2.AuthorMetadata.Value.ForeignAuthorId, Is.EqualTo("hc:123"));
        }

        [Test]
        public void get_book_info_monitors_exactly_one_edition_when_default_ebook_edition_id_is_null()
        {
            // Regression (review-001 high): default_ebook_edition_id is nullable; consumers use
            // .Single(x => x.Monitored), so a fallback must guarantee exactly one monitored edition.
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"" }],
  ""editions"": [
    { ""id"": 1, ""book_id"": 77, ""title"": ""A"", ""pages"": 100, ""users_count"": 5 },
    { ""id"": 2, ""book_id"": 77, ""title"": ""B"", ""pages"": 200, ""users_count"": 50 },
    { ""id"": 3, ""book_id"": 77, ""title"": ""C"", ""pages"": 50, ""users_count"": 50 }
  ],
  ""book_series"": [],
  ""contributions"": [{ ""author_id"": 123, ""book_id"": 77, ""contributable_type"": ""Author"" }]
}");
            _client.SetTable("authors", AuthorJson);

            var result = _subject.GetBookInfo("hc:77");

            Assert.That(result.Item2.Editions.Value, Has.Count.EqualTo(3));
            Assert.That(result.Item2.Editions.Value.Count(x => x.Monitored), Is.EqualTo(1));

            // Most popular (users_count), then most complete (pages): edition 2 over edition 3.
            Assert.That(result.Item2.Editions.Value.Single(x => x.Monitored).ForeignEditionId, Is.EqualTo("hc:2"));
        }

        [Test]
        public void get_book_info_monitors_fallback_when_default_ebook_edition_id_does_not_match()
        {
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""default_ebook_edition_id"": 99 }],
  ""editions"": [
    { ""id"": 1, ""book_id"": 77, ""title"": ""A"", ""users_count"": 7 },
    { ""id"": 2, ""book_id"": 77, ""title"": ""B"", ""users_count"": 3 }
  ],
  ""book_series"": [],
  ""contributions"": [{ ""author_id"": 123, ""book_id"": 77, ""contributable_type"": ""Author"" }]
}");
            _client.SetTable("authors", AuthorJson);

            var result = _subject.GetBookInfo("hc:77");

            Assert.That(result.Item2.Editions.Value.Count(x => x.Monitored), Is.EqualTo(1));
            Assert.That(result.Item2.Editions.Value.Single(x => x.Monitored).ForeignEditionId, Is.EqualTo("hc:1"));
        }

        [Test]
        public void get_book_info_null_series_position_stays_null()
        {
            // Regression: position is nullable; a missing position must stay null, never 0.
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""default_ebook_edition_id"": 1 }],
  ""editions"": [{ ""id"": 1, ""book_id"": 77, ""title"": ""Dune Ebook"", ""users_count"": 10 }],
  ""book_series"": [{
    ""book_id"": 77,
    ""series_id"": 5,
    ""position"": null,
    ""series"": { ""id"": 5, ""name"": ""Dune Chronicles"", ""books_count"": 6, ""author_id"": 123 }
  }],
  ""contributions"": [{ ""author_id"": 123, ""book_id"": 77, ""contributable_type"": ""Author"" }]
}");
            _client.SetTable("authors", AuthorJson);

            var result = _subject.GetBookInfo("hc:77");

            var link = result.Item2.SeriesLinks.Value.Single();
            Assert.That(link.Position, Is.Null);
            Assert.That(link.IsPrimary, Is.True);
        }

        [Test]
        public void get_book_info_with_legacy_id_throws_book_not_found()
        {
            var exception = Assert.Throws<BookNotFoundException>(() => _subject.GetBookInfo("12345"));

            Assert.That(exception, Is.Not.Null);
            Assert.That(exception.ForeignBookId, Is.EqualTo("12345"));
            Assert.That(_client.Calls, Is.Empty);
        }

        [Test]
        public void get_book_info_with_missing_row_throws_book_not_found()
        {
            _client.SetTable("book_detail", @"{ ""books"": [] }");

            var exception = Assert.Throws<BookNotFoundException>(() => _subject.GetBookInfo("hc:404"));

            Assert.That(exception, Is.Not.Null);
            Assert.That(exception.ForeignBookId, Is.EqualTo("hc:404"));
            Assert.That(_client.Calls, Has.Count.EqualTo(1));
        }

        [Test]
        public void get_book_info_without_contributions_throws_book_not_found()
        {
            // Item1 must be an author foreign id; a book with no contributions cannot satisfy
            // the tuple contract, and BookNotFoundException is the failure both callers handle.
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"" }],
  ""editions"": [],
  ""book_series"": [],
  ""contributions"": []
}");

            var exception = Assert.Throws<BookNotFoundException>(() => _subject.GetBookInfo("hc:77"));

            Assert.That(exception, Is.Not.Null);
            Assert.That(exception.ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(_client.Calls, Has.Count.EqualTo(1));
        }

        [Test]
        public void get_changed_authors_returns_empty_set_and_makes_no_client_calls()
        {
            var result = _subject.GetChangedAuthors(DateTime.UtcNow.AddDays(-1));

            Assert.That(result, Is.Not.Null);
            Assert.That(result, Is.Empty);
            Assert.That(_client.Calls, Is.Empty);
        }

        private class FakeHardcoverClient : IHardcoverClient
        {
            private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };

            // Dispatch by GraphQL operation name so the combined multi-root queries resolve to
            // one canned data object each.
            private static readonly Dictionary<string, string> TableByOperation = new Dictionary<string, string>
            {
                { "GetHardcoverAuthor", "authors" },
                { "GetHardcoverAuthors", "authors" },
                { "GetHardcoverAuthorContributions", "author_contributions" },
                { "GetHardcoverAuthorBooks", "author_books" },
                { "GetHardcoverBookDetail", "book_detail" }
            };

            private readonly Dictionary<string, string> _tableData = new Dictionary<string, string>();

            public List<string> Calls { get; } = new List<string>();
            public List<string> Operations { get; } = new List<string>();

            public void SetTable(string table, string dataJson)
            {
                _tableData[table] = dataJson;
            }

            public Task<T> ExecuteAsync<T>(string query, object variables, CancellationToken cancellationToken = default)
                where T : class
            {
                Calls.Add(query);

                var operation = OperationOf(query);
                Operations.Add(operation);

                if (!TableByOperation.TryGetValue(operation, out var table))
                {
                    throw new InvalidOperationException("Unhandled query in fake client: " + query);
                }

                var json = _tableData.TryGetValue(table, out var value) ? value : "{}";

                return Task.FromResult(JsonSerializer.Deserialize<T>(json, SerializerOptions));
            }

            private static string OperationOf(string query)
            {
                var match = Regex.Match(query, @"query\s+(\w+)");

                if (!match.Success)
                {
                    throw new InvalidOperationException("Query is not a named operation: " + query);
                }

                return match.Groups[1].Value;
            }
        }
    }
}
