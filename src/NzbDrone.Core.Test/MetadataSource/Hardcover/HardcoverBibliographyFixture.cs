using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MetadataSource.Hardcover;

namespace NzbDrone.Core.Test.MetadataSource.Hardcover
{
    [TestFixture]
    public class HardcoverBibliographyFixture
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

        private FakeHardcoverClient _client;
        private HardcoverProxy _subject;

        [SetUp]
        public void Setup()
        {
            _client = new FakeHardcoverClient();
            _subject = new HardcoverProxy(_client);
        }

        [Test]
        public void get_author_bibliography_pages_101_contributions_with_keyset_cursor()
        {
            var allIds = Enumerable.Range(1, 101).ToList();

            _client.SetResponse("GetHardcoverAuthor", AuthorJson);
            _client.SetHandler("GetHardcoverAuthorBibliographyContributions", vars =>
            {
                var after = vars.GetProperty("after").GetInt32();
                var pageIds = allIds.Where(id => id > after).Take(100).ToList();
                return BuildContributionsJson(123, pageIds);
            });
            _client.SetHandler("GetHardcoverAuthorBibliographyBooks", vars =>
            {
                var ids = vars.GetProperty("ids").EnumerateArray().Select(x => x.GetInt32()).ToList();
                return BuildBooksJson(ids);
            });

            var result = _subject.GetAuthorBibliography("hc:123");

            Assert.That(result.ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(result.AuthorName, Is.EqualTo("Frank Herbert"));
            Assert.That(result.Overview, Is.EqualTo("Author of Dune."));
            Assert.That(result.RemotePoster, Is.EqualTo("https://img.hardcover.app/authors/123.jpg"));
            Assert.That(result.Books, Has.Count.EqualTo(101));
            Assert.That(result.Books.Select(b => b.ForeignBookId), Is.EquivalentTo(allIds.Select(id => $"hc:{id}")));

            Assert.That(_client.Operations, Is.EqualTo(new[]
            {
                "GetHardcoverAuthor",
                "GetHardcoverAuthorBibliographyContributions",
                "GetHardcoverAuthorBibliographyContributions",
                "GetHardcoverAuthorBibliographyBooks"
            }));

            Assert.That(_client.VariableJson[1], Does.Contain("\"authorId\":123"));
            Assert.That(_client.VariableJson[1], Does.Contain("\"after\":0"));
            Assert.That(_client.VariableJson[2], Does.Contain("\"authorId\":123"));
            Assert.That(_client.VariableJson[2], Does.Contain("\"after\":100"));

            Assert.That(_client.Calls[1], Does.Contain("limit: 100"));
            Assert.That(_client.Calls[1], Does.Contain("_gt"));

            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_with_exact_100_ids_fetches_empty_second_page()
        {
            var allIds = Enumerable.Range(1, 100).ToList();

            _client.SetResponse("GetHardcoverAuthor", AuthorJson);
            _client.SetHandler("GetHardcoverAuthorBibliographyContributions", vars =>
            {
                var after = vars.GetProperty("after").GetInt32();
                var pageIds = allIds.Where(id => id > after).Take(100).ToList();
                return BuildContributionsJson(123, pageIds);
            });
            _client.SetHandler("GetHardcoverAuthorBibliographyBooks", vars =>
            {
                var ids = vars.GetProperty("ids").EnumerateArray().Select(x => x.GetInt32()).ToList();
                return BuildBooksJson(ids);
            });

            var result = _subject.GetAuthorBibliography("hc:123");

            Assert.That(result.Books, Has.Count.EqualTo(100));
            Assert.That(_client.Operations.Count(op => op == "GetHardcoverAuthorBibliographyContributions"), Is.EqualTo(2));
            Assert.That(_client.VariableJson[1], Does.Contain("\"after\":0"));
            Assert.That(_client.VariableJson[2], Does.Contain("\"after\":100"));
            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_throws_when_second_contributions_page_does_not_advance()
        {
            var repeatedPage = BuildContributionsJson(123, Enumerable.Range(1, 100).ToList());

            _client.SetResponse("GetHardcoverAuthor", AuthorJson);
            _client.SetHandler("GetHardcoverAuthorBibliographyContributions", _ => repeatedPage);

            Assert.Throws<HardcoverException>(() => _subject.GetAuthorBibliography("hc:123"));

            Assert.That(_client.Operations, Is.EqualTo(new[]
            {
                "GetHardcoverAuthor",
                "GetHardcoverAuthorBibliographyContributions",
                "GetHardcoverAuthorBibliographyContributions"
            }));
            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_throws_when_full_contributions_page_has_no_positive_book_id()
        {
            var rows = Enumerable.Range(1, 100)
                .Select(i => new { author_id = 123, contributable_id = i, contributable_type = "Edition", primary_override = false })
                .ToList();
            var nonBookPage = JsonSerializer.Serialize(new { contributions = rows });

            _client.SetResponse("GetHardcoverAuthor", AuthorJson);
            _client.SetHandler("GetHardcoverAuthorBibliographyContributions", _ => nonBookPage);

            Assert.Throws<HardcoverException>(() => _subject.GetAuthorBibliography("hc:123"));

            Assert.That(_client.Operations, Is.EqualTo(new[]
            {
                "GetHardcoverAuthor",
                "GetHardcoverAuthorBibliographyContributions"
            }));
            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_batches_1001_ids_into_1000_and_1_without_book_series()
        {
            var allIds = Enumerable.Range(1, 1001).ToList();
            var batchSizes = new List<int>();

            _client.SetResponse("GetHardcoverAuthor", AuthorJson);
            _client.SetHandler("GetHardcoverAuthorBibliographyContributions", vars =>
            {
                var after = vars.GetProperty("after").GetInt32();
                var pageIds = allIds.Where(id => id > after).Take(100).ToList();
                return BuildContributionsJson(123, pageIds);
            });
            _client.SetHandler("GetHardcoverAuthorBibliographyBooks", vars =>
            {
                var ids = vars.GetProperty("ids").EnumerateArray().Select(x => x.GetInt32()).ToList();
                batchSizes.Add(ids.Count);
                return BuildBooksJson(ids);
            });

            var result = _subject.GetAuthorBibliography("hc:123");

            Assert.That(batchSizes, Is.EqualTo(new[] { 1000, 1 }));
            Assert.That(result.Books, Has.Count.EqualTo(1001));
            Assert.That(result.Books.Select(b => b.ForeignBookId), Is.EquivalentTo(allIds.Select(id => $"hc:{id}")));

            var hydrationQueries = _client.Calls
                .Where((_, index) => _client.Operations[index] == "GetHardcoverAuthorBibliographyBooks")
                .ToList();

            Assert.That(hydrationQueries, Has.Count.EqualTo(2));
            foreach (var query in hydrationQueries)
            {
                Assert.That(query, Does.Not.Contain("book_series"));
                Assert.That(query, Does.Contain("limit: 1000"));
                Assert.That(query, Does.Contain("limit: 5000"));
            }

            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_throws_when_second_hydration_batch_fails()
        {
            var allIds = Enumerable.Range(1, 1001).ToList();
            var hydrationCalls = 0;

            _client.SetResponse("GetHardcoverAuthor", AuthorJson);
            _client.SetHandler("GetHardcoverAuthorBibliographyContributions", vars =>
            {
                var after = vars.GetProperty("after").GetInt32();
                var pageIds = allIds.Where(id => id > after).Take(100).ToList();
                return BuildContributionsJson(123, pageIds);
            });
            _client.SetHandler("GetHardcoverAuthorBibliographyBooks", vars =>
            {
                hydrationCalls++;

                if (hydrationCalls == 2)
                {
                    throw new HardcoverException("Upstream error", 502);
                }

                var ids = vars.GetProperty("ids").EnumerateArray().Select(x => x.GetInt32()).ToList();
                return BuildBooksJson(ids);
            });

            Assert.Throws<HardcoverException>(() => _subject.GetAuthorBibliography("hc:123"));
            Assert.That(hydrationCalls, Is.EqualTo(2));
            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_with_zero_contributions_returns_empty_books_and_skips_hydration()
        {
            _client.SetResponse("GetHardcoverAuthor", AuthorJson);
            _client.SetResponse("GetHardcoverAuthorBibliographyContributions", @"{ ""contributions"": [] }");

            var result = _subject.GetAuthorBibliography("hc:123");

            Assert.That(result.ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(result.AuthorName, Is.EqualTo("Frank Herbert"));
            Assert.That(result.Books, Is.Not.Null);
            Assert.That(result.Books, Is.Empty);
            Assert.That(_client.Operations, Is.EqualTo(new[]
            {
                "GetHardcoverAuthor",
                "GetHardcoverAuthorBibliographyContributions"
            }));
            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_with_missing_author_throws_author_not_found_without_contributions_call()
        {
            _client.SetResponse("GetHardcoverAuthor", @"{ ""authors"": [] }");

            var exception = Assert.Throws<AuthorNotFoundException>(() => _subject.GetAuthorBibliography("hc:999"));

            Assert.That(exception, Is.Not.Null);
            Assert.That(exception.ForeignAuthorId, Is.EqualTo("hc:999"));
            Assert.That(_client.Operations, Is.EqualTo(new[] { "GetHardcoverAuthor" }));
            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_dedups_sorts_normalizes_nulls_covers_and_malformed_dates()
        {
            _client.SetResponse("GetHardcoverAuthor", @"{
  ""authors"": [{
    ""id"": 123,
    ""name"": ""Frank Herbert"",
    ""bio"": ""   "",
    ""image"": { ""url"": ""/relative/poster.jpg"" }
  }]
}");

            _client.SetResponse("GetHardcoverAuthorBibliographyContributions", @"{
  ""contributions"": [
    { ""author_id"": 123, ""contributable_id"": 10, ""contributable_type"": ""Book"" },
    { ""author_id"": 123, ""contributable_id"": 2, ""contributable_type"": ""Book"" },
    { ""author_id"": 123, ""contributable_id"": 3, ""contributable_type"": ""Book"" },
    { ""author_id"": 123, ""contributable_id"": 4, ""contributable_type"": ""Book"" },
    { ""author_id"": 123, ""contributable_id"": 5, ""contributable_type"": ""Book"" },
    { ""author_id"": 123, ""contributable_id"": 99, ""contributable_type"": ""Edition"" }
  ]
}");

            _client.SetResponse("GetHardcoverAuthorBibliographyBooks", @"{
  ""books"": [
    { ""id"": 2, ""title"": ""dune"", ""release_date"": ""1965-08-01"", ""default_ebook_edition_id"": 201 },
    { ""id"": 10, ""title"": ""Dune"", ""release_date"": ""1965-08-01"", ""default_ebook_edition_id"": 101 },
    { ""id"": 10, ""title"": ""Duplicate Should Be Dropped"", ""release_date"": ""1900-01-01"" },
    { ""id"": 3, ""title"": ""Alpha Earlier"", ""release_date"": ""1960-05-10"", ""default_ebook_edition_id"": 301 },
    { ""id"": 4, ""title"": ""Undated With Malformed Date"", ""release_date"": ""not-a-valid-date"" },
    { ""id"": 5, ""title"": ""Another Undated"", ""release_date"": null, ""default_ebook_edition_id"": 501 }
  ],
  ""editions"": [
    { ""id"": 200, ""book_id"": 2, ""title"": ""Unmonitored With Cover"", ""users_count"": 5, ""image"": { ""url"": ""https://img.hardcover.app/unmonitored.jpg"" } },
    { ""id"": 201, ""book_id"": 2, ""title"": ""Monitored Without Cover"", ""users_count"": 10 },
    { ""id"": 101, ""book_id"": 10, ""title"": ""Monitored With Cover"", ""users_count"": 10, ""image"": { ""url"": ""https://img.hardcover.app/editions/101.jpg"" } },
    { ""id"": 301, ""book_id"": 3, ""title"": ""Monitored Bad Scheme"", ""users_count"": 10, ""image"": { ""url"": ""javascript:alert(1)"" } },
    { ""id"": 501, ""book_id"": 5, ""title"": ""Undated Edition"", ""users_count"": 10, ""image"": { ""url"": ""http://img.hardcover.app/editions/501.jpg"" } }
  ]
}");

            var result = _subject.GetAuthorBibliography("hc:123");

            Assert.That(result.Overview, Is.Null);
            Assert.That(result.RemotePoster, Is.Null);

            // Expected order:
            // 1. hc:3 (1960-05-10)
            // 2. hc:10 (1965-08-01, "Dune" vs "dune" tie-break on ForeignBookId Ordinal: "hc:10" < "hc:2")
            // 3. hc:2 (1965-08-01, "dune")
            // 4. hc:5 (undated, "Another Undated")
            // 5. hc:4 (undated from malformed release_date, "Undated With Malformed Date")
            Assert.That(result.Books.Select(b => b.ForeignBookId).ToList(), Is.EqualTo(new[]
            {
                "hc:3",
                "hc:10",
                "hc:2",
                "hc:5",
                "hc:4"
            }));

            var hc3 = result.Books[0];
            Assert.That(hc3.Title, Is.EqualTo("Alpha Earlier"));
            Assert.That(hc3.ReleaseDate, Is.EqualTo(new DateTime(1960, 5, 10)));
            Assert.That(hc3.RemoteCover, Is.Null);

            var hc10 = result.Books[1];
            Assert.That(hc10.Title, Is.EqualTo("Dune"));
            Assert.That(hc10.RemoteCover, Is.EqualTo("https://img.hardcover.app/editions/101.jpg"));

            var hc2 = result.Books[2];
            Assert.That(hc2.Title, Is.EqualTo("dune"));
            Assert.That(hc2.RemoteCover, Is.Null);

            var hc5 = result.Books[3];
            Assert.That(hc5.ReleaseDate, Is.Null);
            Assert.That(hc5.RemoteCover, Is.EqualTo("http://img.hardcover.app/editions/501.jpg"));

            var hc4 = result.Books[4];
            Assert.That(hc4.Title, Is.EqualTo("Undated With Malformed Date"));
            Assert.That(hc4.ReleaseDate, Is.Null);
            Assert.That(hc4.RemoteCover, Is.Null);

            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_dedups_duplicate_contributable_id_contribution_rows()
        {
            var hydratedIds = new List<int>();
            var hydrationCalls = 0;

            _client.SetResponse("GetHardcoverAuthor", AuthorJson);
            _client.SetResponse("GetHardcoverAuthorBibliographyContributions", @"{
  ""contributions"": [
    { ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"" },
    { ""author_id"": 123, ""contributable_id"": 77, ""contributable_type"": ""Book"" },
    { ""author_id"": 123, ""contributable_id"": 78, ""contributable_type"": ""Book"" }
  ]
}");
            _client.SetHandler("GetHardcoverAuthorBibliographyBooks", vars =>
            {
                hydrationCalls++;
                var ids = vars.GetProperty("ids").EnumerateArray().Select(x => x.GetInt32()).ToList();
                hydratedIds.AddRange(ids);
                return BuildBooksJson(ids);
            });

            var result = _subject.GetAuthorBibliography("hc:123");

            Assert.That(hydrationCalls, Is.EqualTo(1));
            Assert.That(hydratedIds, Is.EqualTo(new[] { 77, 78 }));
            Assert.That(result.Books, Has.Count.EqualTo(2));
            Assert.That(result.Books.Select(b => b.ForeignBookId), Is.EquivalentTo(new[] { "hc:77", "hc:78" }));
            AssertLegacyAuthorQueriesNeverUsed();
        }

        [Test]
        public void get_author_bibliography_caches_successful_result_and_does_not_cache_failures()
        {
            var authorAttempts = 0;

            _client.SetHandler("GetHardcoverAuthor", _ =>
            {
                authorAttempts++;

                if (authorAttempts == 1)
                {
                    throw new HardcoverException("Temporary failure", 502);
                }

                if (authorAttempts == 2)
                {
                    return @"{ ""authors"": [] }";
                }

                if (authorAttempts == 3)
                {
                    throw HardcoverException.RateLimited("Rate limited upstream", 503);
                }

                return AuthorJson;
            });

            _client.SetResponse("GetHardcoverAuthorBibliographyContributions", BuildContributionsJson(123, new[] { 77 }));
            _client.SetResponse("GetHardcoverAuthorBibliographyBooks", BuildBooksJson(new[] { 77 }));

            // First call fails with HardcoverException -> not cached.
            Assert.Throws<HardcoverException>(() => _subject.GetAuthorBibliography("hc:123"));
            Assert.That(_client.Operations, Has.Count.EqualTo(1));

            // Second call fails with AuthorNotFoundException (404) -> retried and not cached.
            Assert.Throws<AuthorNotFoundException>(() => _subject.GetAuthorBibliography("hc:123"));
            Assert.That(_client.Operations, Has.Count.EqualTo(2));

            // Third call fails with a rate-limited 503 HardcoverException -> retried and not cached.
            var rateLimitedException = Assert.Throws<HardcoverException>(() => _subject.GetAuthorBibliography("hc:123"));
            Assert.That(rateLimitedException, Is.Not.Null);
            Assert.That(rateLimitedException.IsRateLimited, Is.True);
            Assert.That(rateLimitedException.StatusCode, Is.EqualTo(503));
            Assert.That(_client.Operations, Has.Count.EqualTo(3));

            // Fourth call succeeds -> cached.
            var firstSuccess = _subject.GetAuthorBibliography("hc:123");
            var operationsAfterSuccess = _client.Operations.Count;

            Assert.That(firstSuccess.ForeignAuthorId, Is.EqualTo("hc:123"));
            Assert.That(firstSuccess.Books, Has.Count.EqualTo(1));
            Assert.That(operationsAfterSuccess, Is.EqualTo(6));

            // Fifth call hits cache -> zero additional operations, same data.
            var cachedResult = _subject.GetAuthorBibliography("hc:123");

            Assert.That(_client.Operations, Has.Count.EqualTo(operationsAfterSuccess));
            Assert.That(cachedResult.ForeignAuthorId, Is.EqualTo(firstSuccess.ForeignAuthorId));
            Assert.That(cachedResult.AuthorName, Is.EqualTo(firstSuccess.AuthorName));
            Assert.That(cachedResult.Overview, Is.EqualTo(firstSuccess.Overview));
            Assert.That(cachedResult.RemotePoster, Is.EqualTo(firstSuccess.RemotePoster));
            Assert.That(cachedResult.Books, Has.Count.EqualTo(1));
            Assert.That(cachedResult.Books[0].ForeignBookId, Is.EqualTo("hc:77"));

            AssertLegacyAuthorQueriesNeverUsed();
        }

        private void AssertLegacyAuthorQueriesNeverUsed()
        {
            Assert.That(_client.Operations, Has.None.EqualTo("GetHardcoverAuthorContributions"));
            Assert.That(_client.Operations, Has.None.EqualTo("GetHardcoverAuthorBooks"));
        }

        private static string BuildContributionsJson(int authorId, IEnumerable<int> bookIds)
        {
            var contributions = bookIds
                .Select(id => new
                {
                    author_id = authorId,
                    contributable_id = id,
                    contributable_type = "Book",
                    primary_override = true
                })
                .ToList();

            return JsonSerializer.Serialize(new { contributions });
        }

        private static string BuildBooksJson(IEnumerable<int> bookIds)
        {
            var idList = bookIds.ToList();
            var books = idList
                .Select(id => new
                {
                    id,
                    title = $"Book {id}",
                    release_date = "2000-01-01",
                    default_ebook_edition_id = id * 10
                })
                .ToList();

            var editions = idList
                .Select(id => new
                {
                    id = id * 10,
                    book_id = id,
                    title = $"Edition {id}",
                    users_count = 10,
                    image = new { url = $"https://img.hardcover.app/editions/{id * 10}.jpg" }
                })
                .ToList();

            return JsonSerializer.Serialize(new { books, editions });
        }

        private class FakeHardcoverClient : IHardcoverClient
        {
            private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };

            private readonly Dictionary<string, Func<JsonElement, string>> _handlers = new Dictionary<string, Func<JsonElement, string>>();

            public List<string> Calls { get; } = new List<string>();
            public List<string> Operations { get; } = new List<string>();
            public List<string> VariableJson { get; } = new List<string>();

            public void SetResponse(string operation, string dataJson)
            {
                _handlers[operation] = _ => dataJson;
            }

            public void SetHandler(string operation, Func<JsonElement, string> handler)
            {
                _handlers[operation] = handler;
            }

            public Task<T> ExecuteAsync<T>(string query, object variables, CancellationToken cancellationToken = default)
                where T : class
            {
                var serializedVariables = JsonSerializer.Serialize(variables, SerializerOptions);
                var operation = OperationOf(query);

                Calls.Add(query);
                VariableJson.Add(serializedVariables);
                Operations.Add(operation);

                if (!_handlers.TryGetValue(operation, out var handler))
                {
                    throw new InvalidOperationException($"Unhandled operation '{operation}' in fake client.");
                }

                using var doc = JsonDocument.Parse(serializedVariables);
                var json = handler(doc.RootElement);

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
