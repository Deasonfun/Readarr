using System;
using System.Collections.Generic;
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
    public partial class HardcoverProxy
    {
        private const string IdPrefix = "hc:";

        private const string AuthorQuery = @"
            query GetHardcoverAuthor($id: Int!) {
              authors(where: {id: {_eq: $id}}, limit: 1) {
                id
                name
                name_personal
                bio
                slug
                image { url width height }
                books_count
                born_date
                death_date
                born_year
                death_year
                canonical_id
                alias_id
                object_type
                title
              }
            }";

        private const string AuthorsQuery = @"
            query GetHardcoverAuthors($ids: [Int!]!) {
              authors(where: {id: {_in: $ids}}, limit: 100) {
                id
                name
                name_personal
                bio
                slug
                image { url width height }
                books_count
                born_date
                death_date
                born_year
                death_year
                canonical_id
                alias_id
                object_type
                title
              }
            }";

        private const string BookQuery = @"
            query GetHardcoverBook($id: Int!) {
              books(where: {id: {_eq: $id}}, limit: 1) {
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
                editions_count
              }
            }";

        private const string EditionsQuery = @"
            query GetHardcoverEditions($bookId: Int!) {
              editions(where: {book_id: {_eq: $bookId}}) {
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
                users_count
              }
            }";

        private const string BookSeriesQuery = @"
            query GetHardcoverBookSeries($bookId: Int!) {
              book_series(where: {book_id: {_eq: $bookId}}) {
                book_id
                series_id
                position
                series {
                  id
                  name
                  description
                  books_count
                  is_completed
                }
              }
            }";

        private const string ContributionsQuery = @"
            query GetHardcoverContributions($bookId: Int!) {
              contributions(where: {book_id: {_eq: $bookId}}) {
                author_id
                book_id
                contributable_type
                contributor_role_id
              }
            }";

        private readonly IHardcoverClient _client;
        private readonly Logger _logger;

        public HardcoverProxy(IHardcoverClient client)
        {
            _client = client;
            _logger = LogManager.GetCurrentClassLogger();
        }

        public Author GetAuthorInfo(string readarrId, bool useCache = true)
        {
            var authorId = ParseHardcoverAuthorId(readarrId);

            var data = _client.ExecuteAsync<HardcoverAuthorList>(AuthorQuery, new { id = authorId }).GetAwaiter().GetResult();
            var row = data?.Authors?.FirstOrDefault();

            if (row == null)
            {
                _logger.Debug("Hardcover author {0} returned no row", readarrId);
                throw new AuthorNotFoundException(readarrId);
            }

            return MapAuthor(row);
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

            var bookData = _client.ExecuteAsync<HardcoverBookList>(BookQuery, new { id = bookId }).GetAwaiter().GetResult();
            var bookRow = bookData?.Books?.FirstOrDefault();

            if (bookRow == null)
            {
                _logger.Debug("Hardcover book {0} returned no row", id);
                throw new BookNotFoundException(id);
            }

            var editionsData = _client.ExecuteAsync<HardcoverEditionList>(EditionsQuery, new { bookId = bookId }).GetAwaiter().GetResult();
            var seriesData = _client.ExecuteAsync<HardcoverBookSeriesList>(BookSeriesQuery, new { bookId = bookId }).GetAwaiter().GetResult();
            var contributionsData = _client.ExecuteAsync<HardcoverContributionList>(ContributionsQuery, new { bookId = bookId }).GetAwaiter().GetResult();

            var book = MapBook(bookRow, editionsData?.Editions, seriesData?.BookSeries);

            // Role-agnostic contributor list: every contributing author, deduplicated by id.
            var authorIds = (contributionsData?.Contributions ?? new List<HardcoverContribution>())
                .Select(x => x.AuthorId)
                .Distinct()
                .Where(x => x > 0)
                .ToList();

            var authors = new List<AuthorMetadata>();
            if (authorIds.Any())
            {
                var authorsData = _client.ExecuteAsync<HardcoverAuthorList>(AuthorsQuery, new { ids = authorIds }).GetAwaiter().GetResult();
                authors = (authorsData?.Authors ?? new List<HardcoverAuthorResource>())
                    .Select(MapAuthorMetadata)
                    .ToList();
            }
            else
            {
                _logger.Debug("Hardcover book {0} has no recorded contributions", id);
            }

            return Tuple.Create($"hc:{bookId}", book, authors);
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

        private Author MapAuthor(HardcoverAuthorResource row)
        {
            var metadata = MapAuthorMetadata(row);

            var author = new Author
            {
                Metadata = metadata,
                CleanName = Parser.Parser.CleanAuthorName(metadata.Name)
            };

            return author;
        }

        private AuthorMetadata MapAuthorMetadata(HardcoverAuthorResource row)
        {
            var name = ((row.Name.IsNotNullOrWhiteSpace() ? row.Name : row.NamePersonal) ?? string.Empty).CleanSpaces();

            var metadata = new AuthorMetadata
            {
                ForeignAuthorId = $"hc:{row.Id}",
                TitleSlug = row.Id.ToString(),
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

        private Book MapBook(HardcoverBookResource row, List<HardcoverEditionResource> editions, List<HardcoverBookSeriesResource> bookSeries)
        {
            // The Book model exposes no Subtitle/Overview/PageCount/Images members, so those
            // upstream fields (and the book-level image) are deliberately left unmapped.
            var book = new Book
            {
                ForeignBookId = $"hc:{row.Id}",
                TitleSlug = row.Id.ToString(),
                Title = row.Title,
                CleanTitle = Parser.Parser.CleanAuthorName(row.Title),
                ReleaseDate = row.ReleaseDate,
                Ratings = new Ratings
                {
                    Votes = row.RatingsCount,
                    Value = (decimal)row.Rating
                }
            };

            if (editions != null && editions.Any())
            {
                book.Editions = editions.Select(x => MapEdition(x, row.DefaultEbookEditionId)).ToList();
            }
            else
            {
                _logger.Debug("Hardcover book {0} has no editions", row.Id);
                book.Editions = new List<Edition>();
            }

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

            var links = new List<SeriesBookLink>();

            if (bookSeries != null)
            {
                foreach (var seriesRow in bookSeries.Where(x => x.Series != null))
                {
                    var series = MapSeries(seriesRow.Series);

                    var link = new SeriesBookLink
                    {
                        Book = book,
                        Series = series,
                        Position = seriesRow.Position?.ToString(CultureInfo.InvariantCulture)
                    };

                    links.Add(link);
                    series.LinkItems = new List<SeriesBookLink> { link };
                }
            }

            book.SeriesLinks = links;

            // Parity with BookInfoProxy.MapBook: a Hardcover book row always represents a real book record.
            book.AnyEditionOk = true;

            return book;
        }

        private static Edition MapEdition(HardcoverEditionResource row, int? defaultEbookEditionId)
        {
            var edition = new Edition
            {
                ForeignEditionId = $"hc:{row.Id}",
                TitleSlug = row.Id.ToString(),
                Title = row.Title.IsNotNullOrWhiteSpace() ? row.Title.CleanSpaces() : row.Title,
                Isbn13 = row.Isbn13,
                Asin = row.Asin,
                Language = row.Language?.Code2,
                Publisher = row.Publisher?.Name,
                PageCount = row.Pages ?? 0,
                ReleaseDate = row.ReleaseDate,
                Format = row.EditionFormat.IsNotNullOrWhiteSpace() ? row.EditionFormat : row.PhysicalFormat,
                Monitored = defaultEbookEditionId.HasValue && row.Id == defaultEbookEditionId.Value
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

            [JsonPropertyName("release_date")]
            public DateTime? ReleaseDate { get; set; }

            [JsonPropertyName("rating")]
            public float Rating { get; set; }

            [JsonPropertyName("ratings_count")]
            public int RatingsCount { get; set; }

            [JsonPropertyName("default_ebook_edition_id")]
            public int? DefaultEbookEditionId { get; set; }
        }

        public class HardcoverBookList
        {
            [JsonPropertyName("books")]
            public List<HardcoverBookResource> Books { get; set; }
        }

        public class HardcoverEditionResource
        {
            [JsonPropertyName("id")]
            public int Id { get; set; }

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

        public class HardcoverEditionList
        {
            [JsonPropertyName("editions")]
            public List<HardcoverEditionResource> Editions { get; set; }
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
        }

        public class HardcoverBookSeriesList
        {
            [JsonPropertyName("book_series")]
            public List<HardcoverBookSeriesResource> BookSeries { get; set; }
        }

        public class HardcoverContribution
        {
            [JsonPropertyName("author_id")]
            public int AuthorId { get; set; }
        }

        public class HardcoverContributionList
        {
            [JsonPropertyName("contributions")]
            public List<HardcoverContribution> Contributions { get; set; }
        }
    }
}
