namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public interface IProvideAuthorBibliography
    {
        AuthorBibliography GetAuthorBibliography(string foreignAuthorId);
    }
}
