using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Books;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MetadataSource.Hardcover;
using NzbDrone.Test.Common;
using Readarr.Api.V1.Books;

namespace NzbDrone.Api.Test.BookTests
{
    [TestFixture]
    public class BookRequestControllerFixture : TestBase
    {
        private const string ExpectedValidationMessage = "foreignBookId must be a valid Hardcover book id in the form hc:<positive integer>.";

        private BookRequestController _controller;

        [SetUp]
        public void Setup()
        {
            _controller = new BookRequestController(Mocker.GetMock<IBookRequestService>().Object);
        }

        private void SetRequestBody(string body)
        {
            SetRequestBody(Encoding.UTF8.GetBytes(body));
        }

        private void SetRequestBody(byte[] bytes)
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Request.Body = new MemoryStream(bytes);
            httpContext.Request.ContentLength = bytes.Length;

            _controller.ControllerContext = new ControllerContext
            {
                HttpContext = httpContext
            };
        }

        [Test]
        public async Task should_return_201_with_requested_status_for_valid_new_book_request()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:42\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:42"))
                .Returns(new BookRequestResult
                {
                    ForeignBookId = "hc:42",
                    BookId = 101,
                    AuthorId = 17,
                    AuthorAdded = true,
                    SearchQueued = true,
                    AlreadyRequested = false
                });

            var actionResult = await _controller.RequestBook();
            var objectResult = actionResult as ObjectResult;

            objectResult.Should().NotBeNull();
            objectResult.StatusCode.Should().Be(201);

            var resource = objectResult.Value as BookRequestResource;
            resource.Should().NotBeNull();

            var json = STJson.ToJson(resource);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            root.GetProperty("status").GetString().Should().Be("requested");
            root.GetProperty("foreignBookId").GetString().Should().Be("hc:42");
            root.GetProperty("bookId").GetInt32().Should().Be(101);
            root.GetProperty("authorId").GetInt32().Should().Be(17);
            root.GetProperty("authorAdded").GetBoolean().Should().BeTrue();
            root.GetProperty("searchQueued").GetBoolean().Should().BeTrue();

            Mocker.GetMock<IBookRequestService>()
                .Verify(x => x.RequestBook("hc:42"), Times.Once());
        }

        [Test]
        public async Task should_return_200_with_already_requested_status_when_book_was_already_requested()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:42\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:42"))
                .Returns(new BookRequestResult
                {
                    ForeignBookId = "hc:42",
                    BookId = 101,
                    AuthorId = 17,
                    AuthorAdded = false,
                    SearchQueued = true,
                    AlreadyRequested = true
                });

            var okResult = await _controller.RequestBook() as OkObjectResult;

            okResult.Should().NotBeNull();
            okResult.StatusCode.Should().Be(200);

            var json = STJson.ToJson(okResult.Value);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            root.GetProperty("status").GetString().Should().Be("already_requested");
            root.GetProperty("foreignBookId").GetString().Should().Be("hc:42");
            root.GetProperty("bookId").GetInt32().Should().Be(101);
            root.GetProperty("authorId").GetInt32().Should().Be(17);
            root.GetProperty("authorAdded").GetBoolean().Should().BeFalse();
            root.GetProperty("searchQueued").GetBoolean().Should().BeTrue();

            Mocker.GetMock<IBookRequestService>()
                .Verify(x => x.RequestBook("hc:42"), Times.Once());
        }

        [Test]
        public async Task should_accept_valid_json_body_at_exact_4096_byte_limit()
        {
            var payload = "{\"foreignBookId\":\"hc:42\"}";
            var padded = payload.PadRight(4096, ' ');
            SetRequestBody(padded);

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:42"))
                .Returns(new BookRequestResult
                {
                    ForeignBookId = "hc:42",
                    BookId = 101,
                    AuthorId = 17,
                    AuthorAdded = false,
                    SearchQueued = true,
                    AlreadyRequested = false
                });

            var objectResult = await _controller.RequestBook() as ObjectResult;

            objectResult.Should().NotBeNull();
            objectResult.StatusCode.Should().Be(201);

            Mocker.GetMock<IBookRequestService>()
                .Verify(x => x.RequestBook("hc:42"), Times.Once());
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("{not json")]
        [TestCase("{\"foreignBookId\":\"hc:42\",}")]
        [TestCase("{\"foreignBookId\":\"hc:42\"} extra")]
        [TestCase("[]")]
        [TestCase("\"hc:42\"")]
        [TestCase("123")]
        [TestCase("null")]
        [TestCase("{}")]
        [TestCase("{\"bookId\":\"hc:42\"}")]
        [TestCase("{\"ForeignBookId\":\"hc:42\"}")]
        [TestCase("{\"foreignBookId\":\"hc:42\",\"extra\":true}")]
        [TestCase("{\"foreignBookId\":123}")]
        [TestCase("{\"foreignBookId\":null}")]
        [TestCase("{\"foreignBookId\":true}")]
        [TestCase("{\"foreignBookId\":[\"hc:42\"]}")]
        [TestCase("{\"foreignBookId\":{\"id\":\"hc:42\"}}")]
        [TestCase("{\"foreignBookId\":\"hc:1\",\"foreignBookId\":\"hc:2\"}")]
        public async Task should_return_400_without_calling_service_for_invalid_request_body(string rawBody)
        {
            SetRequestBody(rawBody);

            var badRequest = await _controller.RequestBook() as BadRequestObjectResult;

            badRequest.Should().NotBeNull();
            badRequest.StatusCode.Should().Be(400);

            var json = STJson.ToJson(badRequest.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be(ExpectedValidationMessage);

            Mocker.GetMock<IBookRequestService>()
                .Verify(x => x.RequestBook(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public async Task should_return_400_without_calling_service_when_body_exceeds_4096_bytes()
        {
            var payload = "{\"foreignBookId\":\"hc:42\"}";
            var oversized = payload.PadRight(4097, ' ');
            SetRequestBody(oversized);

            var badRequest = await _controller.RequestBook() as BadRequestObjectResult;

            badRequest.Should().NotBeNull();
            badRequest.StatusCode.Should().Be(400);

            var json = STJson.ToJson(badRequest.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be(ExpectedValidationMessage);

            Mocker.GetMock<IBookRequestService>()
                .Verify(x => x.RequestBook(It.IsAny<string>()), Times.Never());
        }

        [TestCase("")]
        [TestCase("123")]
        [TestCase("gr:123")]
        [TestCase("hc:")]
        [TestCase("hc:0")]
        [TestCase("hc:001")]
        [TestCase("hc:-1")]
        [TestCase("hc:+1")]
        [TestCase(" hc:1")]
        [TestCase("hc:1 ")]
        [TestCase("hc:1\n")]
        [TestCase("hc:2147483648")]
        public async Task should_return_400_without_calling_service_for_invalid_foreign_book_id(string invalidId)
        {
            var rawJson = JsonSerializer.Serialize(new { foreignBookId = invalidId });
            SetRequestBody(rawJson);

            var badRequest = await _controller.RequestBook() as BadRequestObjectResult;

            badRequest.Should().NotBeNull();
            badRequest.StatusCode.Should().Be(400);

            var json = STJson.ToJson(badRequest.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be(ExpectedValidationMessage);

            Mocker.GetMock<IBookRequestService>()
                .Verify(x => x.RequestBook(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public async Task should_return_400_with_fixed_sanitized_message_when_service_throws_validation_exception()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:42\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:42"))
                .Throws(new BookRequestValidationException("Internal validation secret-123"));

            var badRequest = await _controller.RequestBook() as BadRequestObjectResult;

            badRequest.Should().NotBeNull();
            badRequest.StatusCode.Should().Be(400);

            var json = STJson.ToJson(badRequest.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be(ExpectedValidationMessage);
            json.Should().NotContain("secret-123");
        }

        [Test]
        public async Task should_return_404_with_fixed_sanitized_message_when_book_not_found()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:999\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:999"))
                .Throws(new BookNotFoundException("hc:999", "Internal secret-token-999 /var/lib/readarr"));

            var notFound = await _controller.RequestBook() as NotFoundObjectResult;

            notFound.Should().NotBeNull();
            notFound.StatusCode.Should().Be(404);

            var json = STJson.ToJson(notFound.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Book not found.");
            json.Should().NotContain("secret-token-999");
            json.Should().NotContain("/var/lib/readarr");
        }

        [Test]
        public async Task should_return_404_with_fixed_sanitized_message_when_author_not_found()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:999\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:999"))
                .Throws(new AuthorNotFoundException("hc:10", "Internal author secret-author-leak"));

            var notFound = await _controller.RequestBook() as NotFoundObjectResult;

            notFound.Should().NotBeNull();
            notFound.StatusCode.Should().Be(404);

            var json = STJson.ToJson(notFound.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Book not found.");
            json.Should().NotContain("secret-author-leak");
        }

        [Test]
        public async Task should_return_503_with_fixed_sanitized_message_when_hardcover_is_rate_limited()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:42\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:42"))
                .Throws(HardcoverException.RateLimited("Rate limited: Bearer secret-token-429", 429));

            var objectResult = await _controller.RequestBook() as ObjectResult;

            objectResult.Should().NotBeNull();
            objectResult.StatusCode.Should().Be(503);

            ExceptionVerification.ExpectedWarns(1);

            var json = STJson.ToJson(objectResult.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Hardcover is temporarily unavailable.");
            json.Should().NotContain("secret-token-429");
            json.Should().NotContain("Rate limited");
        }

        [Test]
        public async Task should_return_502_with_fixed_sanitized_message_when_hardcover_fails()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:42\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:42"))
                .Throws(new HardcoverException("Upstream failed Bearer secret-hc-token <html>502 Bad Gateway</html>", 502));

            var objectResult = await _controller.RequestBook() as ObjectResult;

            objectResult.Should().NotBeNull();
            objectResult.StatusCode.Should().Be(502);

            ExceptionVerification.ExpectedWarns(1);

            var json = STJson.ToJson(objectResult.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Hardcover is unavailable.");
            json.Should().NotContain("secret-hc-token");
            json.Should().NotContain("502 Bad Gateway");
        }

        [Test]
        public async Task should_return_409_with_fixed_sanitized_message_on_conflict()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:42\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:42"))
                .Throws(new BookRequestConflictException("Missing root folder at /mnt/private-library"));

            var conflict = await _controller.RequestBook() as ConflictObjectResult;

            conflict.Should().NotBeNull();
            conflict.StatusCode.Should().Be(409);

            ExceptionVerification.ExpectedWarns(1);

            var json = STJson.ToJson(conflict.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Book request is unavailable.");
            json.Should().NotContain("/mnt/private-library");
        }

        [Test]
        public async Task should_return_502_with_fixed_sanitized_message_on_bad_gateway()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:42\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:42"))
                .Throws(new BookRequestBadGatewayException("Failed writing /var/db/readarr.db with Bearer secret-bg-token"));

            var objectResult = await _controller.RequestBook() as ObjectResult;

            objectResult.Should().NotBeNull();
            objectResult.StatusCode.Should().Be(502);

            ExceptionVerification.ExpectedWarns(1);

            var json = STJson.ToJson(objectResult.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Book request failed.");
            json.Should().NotContain("secret-bg-token");
            json.Should().NotContain("/var/db/readarr.db");
        }

        [Test]
        public async Task should_return_502_with_fixed_sanitized_message_on_unexpected_exception()
        {
            SetRequestBody("{\"foreignBookId\":\"hc:42\"}");

            Mocker.GetMock<IBookRequestService>()
                .Setup(x => x.RequestBook("hc:42"))
                .Throws(new InvalidOperationException("Unexpected internal secret-exception-detail"));

            var objectResult = await _controller.RequestBook() as ObjectResult;

            objectResult.Should().NotBeNull();
            objectResult.StatusCode.Should().Be(502);

            ExceptionVerification.ExpectedWarns(1);

            var json = STJson.ToJson(objectResult.Value);
            using var doc = JsonDocument.Parse(json);

            doc.RootElement.GetProperty("message").GetString().Should().Be("Book request failed.");
            json.Should().NotContain("secret-exception-detail");
        }
    }
}
