using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using NLog;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MetadataSource.Hardcover;
using Readarr.Http;

namespace Readarr.Api.V1.Author
{
    [V1ApiController("author/bibliography")]
    public class AuthorBibliographyController : Controller
    {
        private static readonly Regex ForeignAuthorIdRegex = new Regex(@"\Ahc:[1-9][0-9]*\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly IProvideAuthorBibliography _bibliographyProvider;
        private readonly Logger _logger;

        public AuthorBibliographyController(IProvideAuthorBibliography bibliographyProvider)
        {
            _bibliographyProvider = bibliographyProvider;
            _logger = LogManager.GetCurrentClassLogger();
        }

        [HttpGet]
        public IActionResult Get([FromQuery] string foreignAuthorId)
        {
            if (!IsValidForeignAuthorId(foreignAuthorId))
            {
                return BadRequest(new { message = "foreignAuthorId must be a valid Hardcover author id in the form hc:<positive integer>." });
            }

            try
            {
                var bibliography = _bibliographyProvider.GetAuthorBibliography(foreignAuthorId);
                return Ok(bibliography.ToResource());
            }
            catch (AuthorNotFoundException)
            {
                return NotFound(new { message = "Author not found." });
            }
            catch (HardcoverException ex)
            {
                _logger.Warn(ex, "Hardcover bibliography lookup failed for {0}", foreignAuthorId);

                if (ex.IsRateLimited)
                {
                    return StatusCode(503, new { message = "Hardcover is temporarily unavailable." });
                }

                return StatusCode(502, new { message = "Hardcover is unavailable." });
            }
        }

        private static bool IsValidForeignAuthorId(string foreignAuthorId)
        {
            if (string.IsNullOrEmpty(foreignAuthorId) || !ForeignAuthorIdRegex.IsMatch(foreignAuthorId))
            {
                return false;
            }

            return int.TryParse(foreignAuthorId.Substring(3), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0;
        }
    }
}
