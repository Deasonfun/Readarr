using NzbDrone.Core.Books;

namespace Readarr.Api.V1.Books
{
    public class BookRequestResource
    {
        public string Status { get; set; }
        public string ForeignBookId { get; set; }
        public int BookId { get; set; }
        public int AuthorId { get; set; }
        public bool AuthorAdded { get; set; }
        public bool SearchQueued { get; set; }
    }

    public static class BookRequestResourceMapper
    {
        public static BookRequestResource ToResource(this BookRequestResult model)
        {
            if (model == null)
            {
                return null;
            }

            return new BookRequestResource
            {
                Status = model.AlreadyRequested ? "already_requested" : "requested",
                ForeignBookId = model.ForeignBookId,
                BookId = model.BookId,
                AuthorId = model.AuthorId,
                AuthorAdded = model.AuthorAdded,
                SearchQueued = model.SearchQueued
            };
        }
    }
}
