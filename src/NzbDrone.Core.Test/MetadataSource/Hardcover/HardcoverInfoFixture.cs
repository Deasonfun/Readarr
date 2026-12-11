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
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }]
}";

        private const string AuthorBooksJson = @"{
  ""books"": [{
    ""id"": 77,
    ""title"": ""Dune"",
    ""description"": ""Paul Atreides and the desert planet Arrakis."",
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
    ""description"": ""Paul Atreides and the desert planet Arrakis."",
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
    ""contributable_id"": 77,
    ""contributable_type"": ""Book"",
    ""primary_override"": true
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

            // Review-003 (high): description was selected but never modelled, so Overview was empty
            // on every edition and the detail/search surfaces showed no blurb. Readarr keeps the
            // blurb on Edition, not Book, so it must be copied onto every edition.
            Assert.That(paperback.Overview, Is.EqualTo("Paul Atreides and the desert planet Arrakis."));

            var ebook = book.Editions.Value.Single(x => x.ForeignEditionId == "hc:2");
            Assert.That(ebook.Monitored, Is.True);

            Assert.That(book.SeriesLinks.Value, Has.Count.EqualTo(1));

            var link = book.SeriesLinks.Value[0];
            Assert.That(link.Position, Is.EqualTo("2.5"));

            // Review-003 (low): SeriesPosition stayed 0, so series ordering fell back to insertion order.
            Assert.That(link.SeriesPosition, Is.EqualTo(3));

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
    { ""author_id"": 456, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": false },
    { ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }
  ]
}");
            _client.SetTable("authors", @"{
  ""authors"": [
    { ""id"": 456, ""name"": ""Illustrator Person"" },
    { ""id"": 123, ""name"": ""Frank Herbert"" }
  ]
}");

            var result = _subject.GetBookInfo("hc:77");

            // Documented primary-contributor rule: primary_override wins over response order
            // (the override row is second); review-003 high made the preference live again.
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
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }]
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
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }]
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
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }]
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
            //
            // H-078: one edition row (same shape as the no-editions test's positive control)
            // so execution passes the editions guard and dies at the contributions guard this
            // test names; with "editions": [] the editions guard threw first (review-002
            // Mutation A: deleting the contributions guard left the suite green).
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""default_ebook_edition_id"": 1 }],
  ""editions"": [{ ""id"": 1, ""book_id"": 77, ""title"": ""Dune"", ""edition_format"": ""Ebook"" }],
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

        [Test]
        public void get_author_info_with_only_edition_typed_contribution_has_no_books()
        {
            // Review-003 (high): contributable_type names the target kind (Book/Edition), not the
            // contributor's role. Only Book-targeted contributions feed Author.Books; an
            // Edition-targeted credit must not pick up the book, and the batched book query must
            // not be issued at all. Role discrimination (illustrator/translator credits) is
            // deliberately not attempted: the pinned schema exposes no role vocabulary, only an
            // opaque contributor_role_id.
            _client.SetTable("authors", AuthorJson);
            _client.SetTable("author_contributions", @"{
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 88, ""contributable_type"": ""Edition"" }]
}");
            _client.SetTable("author_books", @"{
  ""books"": [{ ""id"": 88, ""title"": ""Illustrated Work"", ""default_ebook_edition_id"": 1 }],
  ""editions"": [{ ""id"": 1, ""book_id"": 88, ""title"": ""Illustrated Work Ebook"", ""users_count"": 5 }],
  ""book_series"": []
}");

            var result = _subject.GetAuthorInfo("hc:123");

            Assert.That(result.Books.Value, Is.Not.Null);
            Assert.That(result.Books.Value, Is.Empty);
            Assert.That(result.Series.Value, Is.Empty);

            // The Edition-targeted contribution is filtered out, so GetHardcoverAuthorBooks is
            // never reached.
            Assert.That(_client.Operations, Is.EqualTo(new[] { "GetHardcoverAuthor", "GetHardcoverAuthorContributions" }));
        }

        [Test]
        public void get_author_info_with_null_book_rating_maps_without_throwing()
        {
            // Review-002 (high): books.rating is nullable upstream. One unrated book must not
            // fail the whole batched author payload; it maps to a zero rating.
            _client.SetTable("authors", AuthorJson);
            _client.SetTable("author_contributions", @"{
  ""contributions"": [
    { ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true },
    { ""author_id"": 123, ""contributable_id"": 78, ""contributable_type"": ""Book"", ""primary_override"": true }
  ]
}");
            _client.SetTable("author_books", @"{
  ""books"": [
    { ""id"": 77, ""title"": ""Dune"", ""rating"": null, ""ratings_count"": 0, ""default_ebook_edition_id"": 1 },
    { ""id"": 78, ""title"": ""Dune Messiah"", ""rating"": 4.2, ""ratings_count"": 50, ""default_ebook_edition_id"": 2 }
  ],
  ""editions"": [
    { ""id"": 1, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 10 },
    { ""id"": 2, ""book_id"": 78, ""title"": ""Messiah Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 10 }
  ],
  ""book_series"": []
}");

            var result = _subject.GetAuthorInfo("hc:123");

            Assert.That(result.Books.Value, Has.Count.EqualTo(2));

            var unrated = result.Books.Value.Single(x => x.ForeignBookId == "hc:77");
            Assert.That(unrated.Ratings.Value, Is.EqualTo(0m));
            Assert.That(unrated.Ratings.Votes, Is.EqualTo(0));

            var rated = result.Books.Value.Single(x => x.ForeignBookId == "hc:78");
            Assert.That(rated.Ratings.Value, Is.EqualTo(4.2m).Within(0.001m));
            Assert.That(rated.Ratings.Votes, Is.EqualTo(50));
        }

        [Test]
        public void get_book_info_with_null_series_author_id_treats_link_as_primary()
        {
            // Review-002 (high): series.author_id is nullable. A null must not fail the payload;
            // an unattributed series keeps its links primary (the documented tie-break).
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""default_ebook_edition_id"": 1 }],
  ""editions"": [{ ""id"": 1, ""book_id"": 77, ""title"": ""Dune Ebook"", ""edition_format"": ""Ebook"", ""users_count"": 10 }],
  ""book_series"": [{
    ""book_id"": 77,
    ""series_id"": 5,
    ""position"": 1.5,
    ""series"": { ""id"": 5, ""name"": ""Dune Chronicles"", ""books_count"": 6, ""author_id"": null }
  }],
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }]
}");
            _client.SetTable("authors", AuthorJson);

            var result = _subject.GetBookInfo("hc:77");

            var link = result.Item2.SeriesLinks.Value.Single();
            Assert.That(link.IsPrimary, Is.True);
            Assert.That(link.Series.Value.ForeignSeriesId, Is.EqualTo("hc:5"));
        }

        [Test]
        public void get_book_info_with_unresolvable_contributors_throws_book_not_found()
        {
            // Review-002 (low): contributions exist but no author row resolves (deleted/merged
            // upstream, or ids beyond the batch limit). The tuple contract needs an author; the
            // old code threw InvalidOperationException from .First(), which callers do not catch.
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""default_ebook_edition_id"": 1 }],
  ""editions"": [{ ""id"": 1, ""book_id"": 77, ""title"": ""Dune"", ""edition_format"": ""Ebook"" }],
  ""book_series"": [],
  ""contributions"": [{ ""author_id"": 999, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }]
}");
            _client.SetTable("authors", @"{ ""authors"": [] }");

            Assert.Throws<BookNotFoundException>(() => _subject.GetBookInfo("hc:77"));
        }

        [Test]
        public void get_book_info_throws_when_the_book_has_no_editions()
        {
            // Review-003 (medium): consumers call Editions.Value.Single(x => x.Monitored), which
            // throws "Sequence contains no elements" on a book with no editions during cover
            // refresh. Reject it at the provider boundary, as the discovery path already does.
            //
            // Review-001 (medium): the payload carries a resolvable contributor (hc:123 in
            // AuthorJson) so execution passes the contribution checks and actually reaches the
            // editions guard. With "contributions": [] the old payload threw earlier at the
            // no-contributions check and still passed after the guard was deleted. The positive
            // control below flips only the edition count, proving the throw is caused by the
            // empty editions root and not by the contributor data.
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""description"": ""x"", ""default_ebook_edition_id"": null }],
  ""editions"": [],
  ""book_series"": [],
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }]
}");
            _client.SetTable("authors", AuthorJson);

            Assert.Throws<BookNotFoundException>(() => _subject.GetBookInfo("hc:77"));

            // Positive control: identical payload with one edition row returns the tuple.
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""description"": ""x"", ""default_ebook_edition_id"": 1 }],
  ""editions"": [{ ""id"": 1, ""book_id"": 77, ""title"": ""Dune"", ""edition_format"": ""Ebook"" }],
  ""book_series"": [],
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }]
}");

            var result = _subject.GetBookInfo("hc:77");
            Assert.That(result.Item1, Is.EqualTo("hc:123"));
            Assert.That(result.Item2.Editions.Value, Has.Count.EqualTo(1));
        }

        [Test]
        public void get_book_info_attribution_names_an_author_row_present_in_item3()
        {
            // Review-002 (medium): when the primary contributor has no author row and the
            // fallback row is used for the book, Item1 must follow the fallback. RefreshBookService
            // calls GetAuthorInfo(Item1) and would throw AuthorNotFoundException for the missing
            // contributor; AddBookService would match AuthorMetadata to null.
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""default_ebook_edition_id"": 1 }],
  ""editions"": [{ ""id"": 1, ""book_id"": 77, ""title"": ""Dune"", ""edition_format"": ""Ebook"" }],
  ""book_series"": [],
  ""contributions"": [
    { ""author_id"": 999, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true },
    { ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": false }
  ]
}");
            _client.SetTable("authors", AuthorJson);

            var result = _subject.GetBookInfo("hc:77");

            Assert.That(result.Item1, Is.EqualTo("hc:123"), "Item1 must name the fallback row, not the unresolvable contributor");
            Assert.That(result.Item3.Select(x => x.ForeignAuthorId), Does.Contain(result.Item1), "Item1 must always appear in Item3");
        }

        [Test]
        public void get_book_info_posts_expected_variables_and_selection_set()
        {
            // Review-002 (info): the fake now records the posted variables and query text, so a
            // renamed variable or a dropped selection-set field fails here instead of silently
            // returning canned data.
            _client.SetTable("book_detail", @"{
  ""books"": [{ ""id"": 77, ""title"": ""Dune"", ""default_ebook_edition_id"": 1 }],
  ""editions"": [{ ""id"": 1, ""book_id"": 77, ""title"": ""Dune"", ""edition_format"": ""Ebook"" }],
  ""book_series"": [],
  ""contributions"": [{ ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"", ""primary_override"": true }]
}");
            _client.SetTable("authors", AuthorJson);

            _subject.GetBookInfo("hc:77");

            // GetHardcoverBookDetail posts $id; the batched contributor query posts $ids.
            Assert.That(_client.VariableJson[0], Does.Contain("\"id\":77"));
            Assert.That(_client.VariableJson[1], Does.Contain("\"ids\":[123]"));

            // Selection-set drift guard: fields the mapping and the review fixes depend on.
            Assert.That(_client.Calls[0], Does.Contain("rating"));
            Assert.That(_client.Calls[0], Does.Contain("ratings_count"));
            Assert.That(_client.Calls[0], Does.Contain("default_ebook_edition_id"));
            Assert.That(_client.Calls[0], Does.Contain("contributable_type"));
            Assert.That(_client.Calls[1], Does.Contain("name_personal"));

            // Review-003 (critical/medium): the contributions root must use the polymorphic link
            // shape from the pinned SDL -- contributable_id selected, contributable_type "Book"
            // filter, and no book_id anywhere on the block (contributions has no book_id column).
            // A whole-document Contains check cannot see that, so extract the root block.
            var contributionsRoot = RootBlockOf(_client.Calls[0], "contributions");
            Assert.That(contributionsRoot, Does.Contain("contributable_id"));
            Assert.That(contributionsRoot, Does.Not.Contain("book_id"));
            Assert.That(contributionsRoot, Does.Contain(@"contributable_type: {_eq: ""Book""}"));

            // Positive control: editions and book_series legitimately key on book_id.
            Assert.That(RootBlockOf(_client.Calls[0], "editions"), Does.Contain("book_id: {_eq: $id}"));
            Assert.That(RootBlockOf(_client.Calls[0], "book_series"), Does.Contain("book_id: {_eq: $id}"));
        }

        [Test]
        public void get_author_info_posts_expected_variables_and_selection_set()
        {
            _client.SetTable("authors", AuthorJson);
            _client.SetTable("author_contributions", AuthorContributionsJson);
            _client.SetTable("author_books", AuthorBooksJson);

            _subject.GetAuthorInfo("hc:123");

            // GetHardcoverAuthor posts $id, the contributions query posts $authorId, and the
            // batched book query posts $ids.
            Assert.That(_client.VariableJson[0], Does.Contain("\"id\":123"));
            Assert.That(_client.VariableJson[1], Does.Contain("\"authorId\":123"));
            Assert.That(_client.VariableJson[2], Does.Contain("\"ids\":[77]"));

            // The contributions query must carry the polymorphic link shape plus the
            // contributable_type "Book" target filter (review-003 critical/high): book_id is not
            // a contributions column, and Author.Books filters on Book-targeted contributions.
            var contributionsRoot = RootBlockOf(_client.Calls[1], "contributions");
            Assert.That(contributionsRoot, Does.Contain("author_id: {_eq: $authorId}"));
            Assert.That(contributionsRoot, Does.Contain("contributable_id"));
            Assert.That(contributionsRoot, Does.Not.Contain("book_id"));
            Assert.That(contributionsRoot, Does.Contain(@"contributable_type: {_eq: ""Book""}"));

            // The batched book query must keep selecting the nullable numeric fields.
            Assert.That(_client.Calls[2], Does.Contain("rating"));
            Assert.That(_client.Calls[2], Does.Contain("ratings_count"));
            Assert.That(_client.Calls[2], Does.Contain("default_ebook_edition_id"));
        }

        // Extracts one GraphQL root block "name(where: {...}) { ... }" with balanced-bracket
        // matching, so a test can assert the shape of a single root instead of the whole
        // multi-root document (review-003 medium: a whole-document Contains check cannot see a
        // schema-invalid field on one root while another root legitimately uses that field).
        private static string RootBlockOf(string query, string root)
        {
            var marker = root + "(where:";
            var start = query.IndexOf(marker, StringComparison.Ordinal);

            if (start < 0)
            {
                throw new InvalidOperationException($"Query has no '{root}' root: {query}");
            }

            var depth = 0;

            for (var i = start; i < query.Length; i++)
            {
                var c = query[i];

                if (c == '(' || c == '{')
                {
                    depth++;
                }
                else if (c == ')' || c == '}')
                {
                    depth--;

                    if (depth == 0 && c == '}')
                    {
                        return query.Substring(start, i - start + 1);
                    }
                }
            }

            throw new InvalidOperationException($"Unbalanced brackets in query: {query}");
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

            // Review-002 (info): record the serialized posted variables so tests can assert the
            // $id/$authorId/$ids payloads, not just which operation ran.
            public List<string> VariableJson { get; } = new List<string>();

            public void SetTable(string table, string dataJson)
            {
                _tableData[table] = dataJson;
            }

            public Task<T> ExecuteAsync<T>(string query, object variables, CancellationToken cancellationToken = default)
                where T : class
            {
                Calls.Add(query);
                VariableJson.Add(JsonSerializer.Serialize(variables, SerializerOptions));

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
