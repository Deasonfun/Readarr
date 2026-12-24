using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.MetadataSource.Hardcover;

namespace Readarr.Api.V1.Author
{
    public class AuthorBibliographyResource
    {
        public string ForeignAuthorId { get; set; }
        public string AuthorName { get; set; }
        public string Overview { get; set; }
        public string RemotePoster { get; set; }
        public List<AuthorBibliographyBookResource> Books { get; set; } = new List<AuthorBibliographyBookResource>();
    }

    public class AuthorBibliographyBookResource
    {
        public string ForeignBookId { get; set; }
        public string Title { get; set; }
        public DateTime? ReleaseDate { get; set; }
        public string RemoteCover { get; set; }
    }

    public static class AuthorBibliographyResourceMapper
    {
        public static AuthorBibliographyResource ToResource(this AuthorBibliography model)
        {
            if (model == null)
            {
                return null;
            }

            return new AuthorBibliographyResource
            {
                ForeignAuthorId = model.ForeignAuthorId,
                AuthorName = model.AuthorName,
                Overview = model.Overview,
                RemotePoster = model.RemotePoster,
                Books = model.Books?.Select(ToResource).ToList() ?? new List<AuthorBibliographyBookResource>()
            };
        }

        public static AuthorBibliographyBookResource ToResource(this AuthorBibliographyBook model)
        {
            if (model == null)
            {
                return null;
            }

            return new AuthorBibliographyBookResource
            {
                ForeignBookId = model.ForeignBookId,
                Title = model.Title,
                ReleaseDate = model.ReleaseDate,
                RemoteCover = model.RemoteCover
            };
        }
    }
}
