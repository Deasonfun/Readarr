using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
        private FakeHardcoverClient _client;
        private HardcoverProxy _subject;

        [SetUp]
        public void Setup()
        {
            _client = new FakeHardcoverClient();
            _subject = new HardcoverProxy(_client);
        }

        [Test]
        public void get_author_info_maps_author_fields()
        {
            _client.SetTable("authors", @"{
  ""authors"": [{
    ""id"": 123,
    ""name"": ""Frank Herbert"",
    ""name_personal"": ""Herbert, Frank"",
    ""bio"": ""Author of Dune."",
    ""image"": { ""url"": ""https://img.hardcover.app/authors/123.jpg"" },
    ""born_date"": ""1920-10-08"",
    ""death_date"": ""1986-02-11""
  }]
}");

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
            Assert.That(_client.Calls, Has.Count.EqualTo(1));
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
        public void get_book_info_maps_book_editions_series_and_contributors()
        {
            _client.SetTable("books", @"{
  ""books"": [{
    ""id"": 77,
    ""title"": ""Dune"",
    ""release_date"": ""1965-08-01"",
    ""rating"": 4.4,
    ""ratings_count"": 120,
    ""default_ebook_edition_id"": 2
  }]
}");

            _client.SetTable("editions", @"{
  ""editions"": [
    {
      ""id"": 1,
      ""title"": ""Dune Paperback"",
      ""isbn_13"": ""9780441013593"",
      ""asin"": ""B000011JLX"",
      ""pages"": 412,
      ""release_date"": ""2004-12-01"",
      ""publisher"": { ""name"": ""Chilton"" },
      ""language"": { ""code2"": ""en"" },
      ""edition_format"": ""Paperback"",
      ""image"": { ""url"": ""https://img.hardcover.app/editions/1.jpg"" }
    },
    {
      ""id"": 2,
      ""title"": ""Dune Ebook"",
      ""edition_format"": ""Ebook""
    }
  ]
}");

            _client.SetTable("book_series", @"{
  ""book_series"": [{
    ""book_id"": 77,
    ""series_id"": 5,
    ""position"": 2.5,
    ""series"": {
      ""id"": 5,
      ""name"": ""Dune Chronicles"",
      ""description"": ""The Dune series."",
      ""books_count"": 6
    }
  }]
}");

            _client.SetTable("contributions", @"{
  ""contributions"": [{
    ""author_id"": 123,
    ""book_id"": 77,
    ""contributor_role_id"": 1
  }]
}");

            _client.SetTable("authors", @"{
  ""authors"": [{
    ""id"": 123,
    ""name"": ""Frank Herbert"",
    ""bio"": ""Author of Dune.""
  }]
}");

            var result = _subject.GetBookInfo("hc:77");

            Assert.That(result.Item1, Is.EqualTo("hc:77"));

            var book = result.Item2;
            Assert.That(book.ForeignBookId, Is.EqualTo("hc:77"));
            Assert.That(book.Title, Is.EqualTo("Dune"));
            Assert.That(book.ReleaseDate, Is.EqualTo(new DateTime(1965, 8, 1)));
            Assert.That(book.Ratings.Votes, Is.EqualTo(120));
            Assert.That(book.Ratings.Value, Is.EqualTo(4.4m).Within(0.001m));

            Assert.That(book.Editions.Value, Has.Count.EqualTo(2));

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
            Assert.That(link.Series.Value.ForeignSeriesId, Is.EqualTo("hc:5"));
            Assert.That(link.Series.Value.Title, Is.EqualTo("Dune Chronicles"));
            Assert.That(link.Series.Value.Description, Is.EqualTo("The Dune series."));
            Assert.That(link.Series.Value.WorkCount, Is.EqualTo(6));
            Assert.That(link.Book.Value.Title, Is.EqualTo("Dune"));

            Assert.That(result.Item3, Has.Count.EqualTo(1));
            Assert.That(result.Item3[0].ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(result.Item3[0].Name, Is.EqualTo("Frank Herbert"));
            Assert.That(result.Item3[0].Overview, Is.EqualTo("Author of Dune."));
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
            _client.SetTable("books", @"{ ""books"": [] }");

            var exception = Assert.Throws<BookNotFoundException>(() => _subject.GetBookInfo("hc:404"));

            Assert.That(exception, Is.Not.Null);
            Assert.That(exception.ForeignBookId, Is.EqualTo("hc:404"));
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

            private readonly Dictionary<string, string> _tableData = new Dictionary<string, string>();

            public List<string> Calls { get; } = new List<string>();

            public void SetTable(string table, string dataJson)
            {
                _tableData[table] = dataJson;
            }

            public Task<T> ExecuteAsync<T>(string query, object variables, CancellationToken cancellationToken = default)
                where T : class
            {
                Calls.Add(query);

                var table = TableOf(query);
                var json = _tableData.TryGetValue(table, out var value) ? value : "{}";

                return Task.FromResult(JsonSerializer.Deserialize<T>(json, SerializerOptions));
            }

            private static string TableOf(string query)
            {
                if (query.Contains("book_series(where"))
                {
                    return "book_series";
                }

                if (query.Contains("authors(where"))
                {
                    return "authors";
                }

                if (query.Contains("books(where"))
                {
                    return "books";
                }

                if (query.Contains("editions(where"))
                {
                    return "editions";
                }

                if (query.Contains("contributions(where"))
                {
                    return "contributions";
                }

                throw new InvalidOperationException("Unhandled query in fake client: " + query);
            }
        }
    }
}
