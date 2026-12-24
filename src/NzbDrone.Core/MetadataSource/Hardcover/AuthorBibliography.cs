using System;
using System.Collections.Generic;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public class AuthorBibliography
    {
        public string ForeignAuthorId { get; set; }
        public string AuthorName { get; set; }
        public string Overview { get; set; }
        public string RemotePoster { get; set; }
        public List<AuthorBibliographyBook> Books { get; set; } = new List<AuthorBibliographyBook>();
    }

    public class AuthorBibliographyBook
    {
        public string ForeignBookId { get; set; }
        public string Title { get; set; }
        public DateTime? ReleaseDate { get; set; }
        public string RemoteCover { get; set; }
    }
}
