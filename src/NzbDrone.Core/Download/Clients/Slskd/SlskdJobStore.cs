using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Core.Soulseek;

namespace NzbDrone.Core.Download.Clients.Slskd
{
    public class SlskdOwnedJob
    {
        public string Id { get; set; }
        public int ClientId { get; set; }
        public string BaseUrl { get; set; }
        public string Username { get; set; }
        public string Title { get; set; }
        public string Destination { get; set; }
        public string CompletedDownloadRoot { get; set; }
        public List<SlskdFile> Files { get; set; } = new List<SlskdFile>();
        public List<SlskdTransfer> Transfers { get; set; } = new List<SlskdTransfer>();

        // Prepared is written durably before POST. It deliberately never becomes successful just from polling.
        public string Phase { get; set; } = "Prepared";
        public bool EnqueueUncertain { get; set; } = true;
        public bool ReadyForImport { get; set; }
        public string Error { get; set; }
    }

    public interface ISlskdJobStore
    {
        List<SlskdOwnedJob> Load(int clientId, string baseUrl);
        void Save(SlskdOwnedJob job);
        void Delete(string id);
    }

    public class SlskdJobStore : ISlskdJobStore
    {
        private static readonly object Gate = new object();
        private readonly string _directory;

        public SlskdJobStore(IAppFolderInfo appFolderInfo)
        {
            _directory = Path.Combine(appFolderInfo.AppDataFolder, "slskd-jobs");
        }

        private string FilePath(string id)
        {
            if (!Guid.TryParseExact(id, "D", out _))
            {
                throw new InvalidDataException("Invalid slskd job identifier");
            }

            return Path.Combine(_directory, id + ".json");
        }

        public List<SlskdOwnedJob> Load(int clientId, string baseUrl)
        {
            lock (Gate)
            {
                if (!Directory.Exists(_directory))
                {
                    return new List<SlskdOwnedJob>();
                }

                var result = new List<SlskdOwnedJob>();
                foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
                {
                    var job = JsonSerializer.Deserialize<SlskdOwnedJob>(File.ReadAllText(path));
                    if (job == null || FilePath(job.Id) != path || !SlskdPathSafety.ValidDestination(job.Id, job.Destination) ||
                        !SlskdPathSafety.ValidRoot(job.CompletedDownloadRoot) || job.Files == null || job.Files.Count == 0 || job.Transfers == null)
                    {
                        // Fail closed: never silently discard ownership, or fall back to global transfer discovery.
                        throw new InvalidDataException("Invalid slskd ownership journal: " + Path.GetFileName(path));
                    }

                    if (job.ClientId == clientId && job.BaseUrl == baseUrl)
                    {
                        result.Add(job);
                    }
                }

                return result;
            }
        }

        public void Save(SlskdOwnedJob job)
        {
            lock (Gate)
            {
                Directory.CreateDirectory(_directory);
                var path = FilePath(job.Id);
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                    {
                        JsonSerializer.Serialize(stream, job);
                        stream.Flush(true);
                    }

                    File.Move(temporary, path, true);
                }
                finally
                {
                    if (File.Exists(temporary))
                    {
                        File.Delete(temporary);
                    }
                }
            }
        }

        public void Delete(string id)
        {
            lock (Gate)
            {
                File.Delete(FilePath(id));
            }
        }
    }
}
