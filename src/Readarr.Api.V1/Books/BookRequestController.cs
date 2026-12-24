using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using NLog;
using NzbDrone.Core.Books;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MetadataSource.Hardcover;
using Readarr.Http;

namespace Readarr.Api.V1.Books
{
    [V1ApiController("book")]
    public class BookRequestController : Controller
    {
        private const int MaxRequestBodyBytes = 4096;
        private const string InvalidForeignBookIdMessage = "foreignBookId must be a valid Hardcover book id in the form hc:<positive integer>.";
        private const string ConflictMessage = "Book request is unavailable.";
        private const string NotFoundMessage = "Book not found.";
        private const string HardcoverRateLimitedMessage = "Hardcover is temporarily unavailable.";
        private const string HardcoverUnavailableMessage = "Hardcover is unavailable.";
        private const string RequestFailedMessage = "Book request failed.";

        private readonly IBookRequestService _bookRequestService;
        private readonly Logger _logger;

        public BookRequestController(IBookRequestService bookRequestService)
        {
            _bookRequestService = bookRequestService;
            _logger = LogManager.GetCurrentClassLogger();
        }

        [HttpPost("request")]
        public async Task<IActionResult> RequestBook()
        {
            byte[] bodyBytes;

            try
            {
                bodyBytes = await ReadRequestBodyAsync();
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Failed to read book request body");
                return StatusCode(502, new { message = RequestFailedMessage });
            }

            if (bodyBytes == null || !TryParseForeignBookId(bodyBytes, out var foreignBookId))
            {
                return BadRequest(new { message = InvalidForeignBookIdMessage });
            }

            try
            {
                var result = _bookRequestService.RequestBook(foreignBookId);
                if (result == null)
                {
                    _logger.Warn("Book request service returned no result for {0}", foreignBookId);
                    return StatusCode(502, new { message = RequestFailedMessage });
                }

                var resource = result.ToResource();

                if (result.AlreadyRequested)
                {
                    return Ok(resource);
                }

                return StatusCode(201, resource);
            }
            catch (BookRequestValidationException)
            {
                return BadRequest(new { message = InvalidForeignBookIdMessage });
            }
            catch (BookRequestConflictException ex)
            {
                _logger.Warn(ex, "Book request unavailable for {0}", foreignBookId);
                return Conflict(new { message = ConflictMessage });
            }
            catch (BookNotFoundException)
            {
                return NotFound(new { message = NotFoundMessage });
            }
            catch (AuthorNotFoundException)
            {
                return NotFound(new { message = NotFoundMessage });
            }
            catch (HardcoverException ex)
            {
                _logger.Warn(ex, "Hardcover book request failed for {0}", foreignBookId);

                if (ex.IsRateLimited)
                {
                    return StatusCode(503, new { message = HardcoverRateLimitedMessage });
                }

                return StatusCode(502, new { message = HardcoverUnavailableMessage });
            }
            catch (BookRequestBadGatewayException ex)
            {
                _logger.Warn(ex, "Book request failed for {0}", foreignBookId);
                return StatusCode(502, new { message = RequestFailedMessage });
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Book request failed unexpectedly for {0}", foreignBookId);
                return StatusCode(502, new { message = RequestFailedMessage });
            }
        }

        private async Task<byte[]> ReadRequestBodyAsync()
        {
            if (Request?.Body == null)
            {
                return Array.Empty<byte>();
            }

            var cancellationToken = HttpContext?.RequestAborted ?? CancellationToken.None;
            var buffer = new byte[MaxRequestBodyBytes + 1];
            var totalRead = 0;

            while (totalRead < buffer.Length)
            {
                var bytesRead = await Request.Body.ReadAsync(buffer, totalRead, buffer.Length - totalRead, cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                totalRead += bytesRead;
            }

            if (totalRead > MaxRequestBodyBytes)
            {
                return null;
            }

            if (totalRead == 0)
            {
                return Array.Empty<byte>();
            }

            var result = new byte[totalRead];
            Buffer.BlockCopy(buffer, 0, result, 0, totalRead);
            return result;
        }

        private static bool TryParseForeignBookId(ReadOnlySpan<byte> utf8Json, out string foreignBookId)
        {
            foreignBookId = null;

            if (utf8Json.IsEmpty)
            {
                return false;
            }

            try
            {
                var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow
                });

                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    return false;
                }

                var propertyCount = 0;
                var sawEndObject = false;

                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndObject)
                    {
                        sawEndObject = true;
                        break;
                    }

                    if (reader.TokenType != JsonTokenType.PropertyName)
                    {
                        foreignBookId = null;
                        return false;
                    }

                    propertyCount++;
                    if (propertyCount > 1)
                    {
                        foreignBookId = null;
                        return false;
                    }

                    var propertyName = reader.GetString();
                    if (!string.Equals(propertyName, "foreignBookId", StringComparison.Ordinal))
                    {
                        foreignBookId = null;
                        return false;
                    }

                    if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                    {
                        foreignBookId = null;
                        return false;
                    }

                    foreignBookId = reader.GetString();
                }

                if (!sawEndObject || propertyCount != 1)
                {
                    foreignBookId = null;
                    return false;
                }

                if (reader.Read())
                {
                    foreignBookId = null;
                    return false;
                }

                if (!BookRequestService.IsValidForeignBookId(foreignBookId))
                {
                    foreignBookId = null;
                    return false;
                }

                return true;
            }
            catch (JsonException)
            {
                foreignBookId = null;
                return false;
            }
        }
    }
}
