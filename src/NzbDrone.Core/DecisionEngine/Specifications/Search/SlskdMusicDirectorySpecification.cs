using System;
using System.IO;
using System.Linq;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.DecisionEngine.Specifications.Search
{
    public class SlskdMusicDirectorySpecification : IDecisionEngineSpecification
    {
        private static readonly string[] AudioExtensions = { ".mp3", ".m4b", ".m4a", ".flac", ".ogg", ".opus", ".aac", ".wma", ".wav" };

        public SpecificationPriority Priority => SpecificationPriority.Default;
        public RejectionType Type => RejectionType.Permanent;

        public Decision IsSatisfiedBy(RemoteBook remoteBook, SearchCriteriaBase searchCriteria)
        {
            if (remoteBook.Release.DownloadProtocol != DownloadProtocol.Soulseek || remoteBook.Release.Soulseek?.Files == null)
            {
                return Decision.Accept();
            }

            foreach (var file in remoteBook.Release.Soulseek.Files)
            {
                if (string.IsNullOrWhiteSpace(file.Filename) || !AudioExtensions.Contains(Path.GetExtension(file.Filename), StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var folders = file.Filename.Replace('\\', '/').Split('/').SkipLast(1)
                    .Select(f => f.Trim().ToLowerInvariant()).ToList();
                var musicFolder = folders.Any(f => f == "music" || f == "albums" || f == "soundtracks");
                var audiobookFolder = folders.Any(f => f == "audiobook" || f == "audiobooks" || f == "audio books" || f == "spoken word");
                if (musicFolder && !audiobookFolder)
                {
                    return Decision.Reject("Soulseek audio is shared in a music/album directory without audiobook identification; requires manual review");
                }
            }

            return Decision.Accept();
        }
    }
}
