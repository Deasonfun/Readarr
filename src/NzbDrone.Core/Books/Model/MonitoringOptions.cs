using System.Collections.Generic;
using NzbDrone.Core.Datastore;

namespace NzbDrone.Core.Books
{
    public class MonitoringOptions : IEmbeddedDocument
    {
        public MonitoringOptions()
        {
            BooksToMonitor = new List<string>();
        }

        public MonitorTypes Monitor { get; set; } = MonitorTypes.None;
        public List<string> BooksToMonitor { get; set; }
        public bool Monitored { get; set; }
    }
}
