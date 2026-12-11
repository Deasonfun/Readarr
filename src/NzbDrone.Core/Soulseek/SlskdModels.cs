using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NzbDrone.Core.Soulseek
{
    public interface ISlskdSettings
    {
        string BaseUrl { get; set; }
        string ApiKey { get; set; }
    }

    public class SlskdFile
    {
        public string Filename { get; set; }
        public long Size { get; set; }
        public string Extension { get; set; }
    }

    public class SlskdResponse
    {
        public string Username { get; set; }
        public List<SlskdFile> Files { get; set; } = new List<SlskdFile>();
        public bool HasFreeUploadSlot { get; set; }
        public long QueueLength { get; set; }
        public int UploadSpeed { get; set; }
    }

    public class SlskdSearch
    {
        public string Id { get; set; }
        public bool IsComplete { get; set; }
        public long ResponseCount { get; set; }
    }

    public class SoulseekRelease
    {
        public string BaseUrl { get; set; }
        public string Username { get; set; }
        public List<SlskdFile> Files { get; set; } = new List<SlskdFile>();
    }

    public class SlskdDownloadConfiguration
    {
        public string DownloadsRoot { get; set; }
        public string Subdirectory { get; set; }
    }

    public class SlskdHttpException : InvalidOperationException
    {
        public int StatusCode { get; }
        public bool IsDefinitiveEnqueueRejection => StatusCode == 400 || StatusCode == 401 || StatusCode == 403 || StatusCode == 404 || StatusCode == 429;

        public SlskdHttpException(int statusCode)
            : base("slskd returned HTTP " + statusCode)
        {
            StatusCode = statusCode;
        }
    }

    public class SlskdBatchOptions
    {
        public string Destination { get; set; }
    }

    public class SlskdBatch
    {
        public string Id { get; set; }
        public string Username { get; set; }
        public SlskdBatchOptions Options { get; set; }
        public List<SlskdTransfer> Transfers { get; set; } = new List<SlskdTransfer>();
    }

    public class SlskdTransfer : SlskdFile
    {
        public string Id { get; set; }
        public string State { get; set; }
        public long BytesTransferred { get; set; }
        public long BytesRemaining { get; set; }
        public bool Removed { get; set; }

        public bool HasState(string flag) => Array.Exists((State ?? string.Empty).Split(','), x => x.Trim().Equals(flag, StringComparison.OrdinalIgnoreCase));
        public bool IsFailure => HasState("Errored") || HasState("Cancelled") || HasState("Rejected") || HasState("TimedOut") || HasState("Aborted");
        public bool IsSuccess => HasState("Completed") && HasState("Succeeded") && !IsFailure;
    }

    public class SlskdEnqueueFailure
    {
        public string Filename { get; set; }
        public string Message { get; set; }
    }

    public class SlskdEnqueueResult
    {
        public SlskdBatch Batch { get; set; }
        public List<SlskdEnqueueFailure> Failures { get; set; } = new List<SlskdEnqueueFailure>();
    }

    public interface ISlskdProxy
    {
        Task TestConnection(ISlskdSettings settings);
        Task<SlskdSearch> CreateSearch(ISlskdSettings settings, string query, int timeoutSeconds);
        Task<SlskdSearch> GetSearch(ISlskdSettings settings, string id);
        Task<List<SlskdResponse>> GetResponses(ISlskdSettings settings, string id);
        Task StopSearch(ISlskdSettings settings, string id);
        Task DeleteSearch(ISlskdSettings settings, string id);
        Task<List<SlskdFile>> BrowseDirectory(ISlskdSettings settings, string username, string directory);
        Task<SlskdEnqueueResult> EnqueueBatch(ISlskdSettings settings, string id, string username, List<SlskdFile> files, string destination);
        Task<SlskdBatch> GetBatch(ISlskdSettings settings, string id);
        Task RemoveTransfer(ISlskdSettings settings, string username, string transferId);
        Task<SlskdTransfer> GetTransfer(ISlskdSettings settings, string username, string transferId);
        Task<SlskdDownloadConfiguration> GetDownloadConfiguration(ISlskdSettings settings);
    }
}
