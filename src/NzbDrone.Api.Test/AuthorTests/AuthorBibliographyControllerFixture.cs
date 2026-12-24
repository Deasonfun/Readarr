using System;
using System.Collections.Generic;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MetadataSource.Hardcover;
using NzbDrone.Test.Common;
using Readarr.Api.V1.Author;

namespace NzbDrone.Api.Test.AuthorTests
{
    [TestFixture]
    public class AuthorBibliographyControllerFixture : TestBase
    {
        private AuthorBibliographyController _controller;

        [SetUp]
        public void Setup()
        {
            _controller = new AuthorBibliographyController(Mocker.GetMock<IProvideAuthorBibliography>().Object);
        }

        [Test]
        public void should_return_mapped_bibliography_serialized_in_camel_case_with_null_optionals_omitted()
        {
            var bibliography = new AuthorBibliography
            {
                ForeignAuthorId = "hc:123",
                AuthorName = "Frank Herbert",
                Overview = null,
                RemotePoster = null,
                Books = new List<AuthorBibliographyBook>
                {
                    new AuthorBibliographyBook
                    {
                        ForeignBookId = "hc:77",
                        Title = "Dune",
                        ReleaseDate = new DateTime(1965, 8, 1, 0, 0, 0, DateTimeKind.Utc),
                        RemoteCover = "https://img.hardcover.app/editions/1.jpg"
                    },
                    new AuthorBibliographyBook
                    {
                        ForeignBookId = "hc:78",
                        Title = "Undated Work",
                        ReleaseDate = null,
                        RemoteCover = null
                    }
                }
            };

            Mocker.GetMock<IProvideAuthorBibliography>()
                .Setup(x => x.GetAuthorBibliography("hc:123"))
                .Returns(bibliography);

            var actionResult = _controller.Get("hc:123");
            var okResult = actionResult as OkObjectResult;

            okResult.Should().NotBeNull();
            okResult.StatusCode.Should().Be(200);

            var resource = okResult.Value as AuthorBibliographyResource;
            resource.Should().NotBeNull();

            var json = STJson.ToJson(resource);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            root.GetProperty("foreignAuthorId").GetString().Should().Be("hc:123");
            root.GetProperty("authorName").GetString().Should().Be("Frank Herbert");
            root.TryGetProperty("overview", out _).Should().BeFalse();
            root.TryGetProperty("remotePoster", out _).Should().BeFalse();

            var books = root.GetProperty("books");
            books.GetArrayLength().Should().Be(2);

            var firstBook = books[0];
            firstBook.GetProperty("foreignBookId").GetString().Should().Be("hc:77");
            firstBook.GetProperty("title").GetString().Should().Be("Dune");
            firstBook.GetProperty("releaseDate").GetDateTime().Should().Be(new DateTime(1965, 8, 1, 0, 0, 0, DateTimeKind.Utc));
            firstBook.GetProperty("remoteCover").GetString().Should().Be("https://img.hardcover.app/editions/1.jpg");

            var secondBook = books[1];
            secondBook.GetProperty("foreignBookId").GetString().Should().Be("hc:78");
            secondBook.GetProperty("title").GetString().Should().Be("Undated Work");
            secondBook.TryGetProperty("releaseDate", out _).Should().BeFalse();
            secondBook.TryGetProperty("remoteCover", out _).Should().BeFalse();

            Mocker.GetMock<IProvideAuthorBibliography>()
                .Verify(x => x.GetAuthorBibliography("hc:123"), Times.Once());
        }

        [Test]
        public void should_return_200_with_empty_books_array_for_zero_credit_author()
        {
            var bibliography = new AuthorBibliography
            {
                ForeignAuthorId = "hc:123",
                AuthorName = "New Author",
                Overview = "Author bio.",
                RemotePoster = "https://img.hardcover.app/authors/123.jpg",
                Books = new List<AuthorBibliographyBook>()
            };

            Mocker.GetMock<IProvideAuthorBibliography>()
                .Setup(x => x.GetAuthorBibliography("hc:123"))
                .Returns(bibliography);

            var okResult = _controller.Get("hc:123") as OkObjectResult;

            okResult.Should().NotBeNull();
            okResult.StatusCode.Should().Be(200);

            var json = STJson.ToJson(okResult.Value);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            root.GetProperty("foreignAuthorId").GetString().Should().Be("hc:123");
            root.GetProperty("authorName").GetString().Should().Be("New Author");
            root.GetProperty("overview").GetString().Should().Be("Author bio.");
            root.GetProperty("remotePoster").GetString().Should().Be("https://img.hardcover.app/authors/123.jpg");

            var books = root.GetProperty("books");
            books.ValueKind.Should().Be(JsonValueKind.Array);
            books.GetArrayLength().Should().Be(0);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("123")]
        [TestCase("gr:123")]
        [TestCase("hc:")]
        [TestCase("hc:0")]
        [TestCase("hc:-1")]
        [TestCase("hc:+1")]
        [TestCase("hc:001")]
        [TestCase(" hc:123")]
        [TestCase("hc:123 ")]
        [TestCase("hc: 123")]
        [TestCase("hc:123\n")]
        [TestCase("hc:abc")]
        [TestCase("hc:2147483648")]
        [TestCase("hc:99999999999999999999")]
        public void should_return_400_without_calling_provider_for_invalid_foreign_author_id(string invalidId)
        {
            var badRequest = _controller.Get(invalidId) as BadRequestObjectResult;

            badRequest.Should().NotBeNull();
            badRequest.StatusCode.Should().Be(400);

            var json = STJson.ToJson(badRequest.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should()
                .Be("foreignAuthorId must be a valid Hardcover author id in the form hc:<positive integer>.");

            Mocker.GetMock<IProvideAuthorBibliography>()
                .Verify(x => x.GetAuthorBibliography(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void should_return_404_with_fixed_message_when_author_not_found()
        {
            Mocker.GetMock<IProvideAuthorBibliography>()
                .Setup(x => x.GetAuthorBibliography("hc:999"))
                .Throws(new AuthorNotFoundException("hc:999", "Internal detail should not leak"));

            var notFound = _controller.Get("hc:999") as NotFoundObjectResult;

            notFound.Should().NotBeNull();
            notFound.StatusCode.Should().Be(404);

            var json = STJson.ToJson(notFound.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Author not found.");
            json.Should().NotContain("Internal detail should not leak");
        }

        [Test]
        public void should_return_503_with_fixed_message_when_hardcover_is_rate_limited()
        {
            Mocker.GetMock<IProvideAuthorBibliography>()
                .Setup(x => x.GetAuthorBibliography("hc:123"))
                .Throws(HardcoverException.RateLimited("Rate limited: Bearer secret-token-123", 429));

            var objectResult = _controller.Get("hc:123") as ObjectResult;

            objectResult.Should().NotBeNull();
            objectResult.StatusCode.Should().Be(503);

            var json = STJson.ToJson(objectResult.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Hardcover is temporarily unavailable.");
            json.Should().NotContain("secret-token-123");
            json.Should().NotContain("Rate limited");
        }

        [Test]
        public void should_return_502_with_fixed_message_without_leaking_upstream_details_on_hardcover_error()
        {
            Mocker.GetMock<IProvideAuthorBibliography>()
                .Setup(x => x.GetAuthorBibliography("hc:123"))
                .Throws(new HardcoverException("Upstream failed with Bearer fake-secret-token body: <html>502 Bad Gateway</html>", 502));

            var objectResult = _controller.Get("hc:123") as ObjectResult;

            objectResult.Should().NotBeNull();
            objectResult.StatusCode.Should().Be(502);

            var json = STJson.ToJson(objectResult.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Hardcover is unavailable.");
            json.Should().NotContain("fake-secret-token");
            json.Should().NotContain("502 Bad Gateway");
        }
    }
}
