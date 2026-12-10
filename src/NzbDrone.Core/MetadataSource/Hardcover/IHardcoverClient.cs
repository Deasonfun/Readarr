using System.Threading;
using System.Threading.Tasks;

namespace NzbDrone.Core.MetadataSource.Hardcover
{
    public interface IHardcoverClient
    {
        Task<T> ExecuteAsync<T>(string query, object variables, CancellationToken cancellationToken = default)
            where T : class;
    }
}
