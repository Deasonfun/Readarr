using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation.Results;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.RemotePathMappings;
using NzbDrone.Core.Soulseek;

namespace NzbDrone.Core.Download.Clients.Slskd
{
    public class Slskd : DownloadClientBase<SlskdSettings>
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private readonly ISlskdProxy _proxy;
        private readonly ISlskdJobStore _jobs;

        public Slskd(ISlskdProxy proxy,
                     ISlskdJobStore jobs,
                     IConfigService configService,
                     IDiskProvider diskProvider,
                     IRemotePathMappingService remotePathMappingService,
                     Logger logger)
            : base(configService, diskProvider, remotePathMappingService, logger)
        {
            _proxy = proxy;
            _jobs = jobs;
        }

        public override string Name => "slskd";
        public override DownloadProtocol Protocol => DownloadProtocol.Soulseek;

        private string Instance => SlskdProxy.NormalizeBaseUrl(Settings.BaseUrl);

        private async Task ValidateServerConfiguration()
        {
            var configuration = await _proxy.GetDownloadConfiguration(Settings);
            if (configuration == null || string.IsNullOrWhiteSpace(configuration.Subdirectory) || configuration.Subdirectory == "{}")
            {
                throw new DownloadClientException("slskd destination subdirectory must not be '{}' or empty; use its default '${SOURCE_DIRECTORY}' so batch destinations remain isolated");
            }

            if (!SlskdPathSafety.ValidRoot(configuration.DownloadsRoot) || new OsPath(configuration.DownloadsRoot) != new OsPath(Settings.CompletedDownloadRoot))
            {
                throw new DownloadClientException("Completed Download Root must match slskd's directories.downloads; use Remote Path Mappings for Readarr's local path");
            }
        }

        private OsPath OutputPath(SlskdOwnedJob job)
        {
            if (!SlskdPathSafety.ValidRoot(job.CompletedDownloadRoot) || !SlskdPathSafety.ValidDestination(job.Id, job.Destination))
            {
                throw new DownloadClientException("Invalid slskd job output path");
            }

            var root = new OsPath(job.CompletedDownloadRoot);
            var remote = root + new OsPath(job.Destination, root.Kind);
            var host = new Uri(job.BaseUrl).Host;
            var local = _remotePathMappingService.RemapRemoteToLocal(host, remote);
            var localRoot = _remotePathMappingService.RemapRemoteToLocal(host, root);
            if (local.IsEmpty || !local.IsRooted || !local.IsValid || localRoot.IsEmpty ||
                local != localRoot + new OsPath(job.Destination, localRoot.Kind))
            {
                throw new DownloadClientException("slskd job path is not usable on this host; configure Remote Path Mappings");
            }

            return local;
        }

        private static void ValidateManifest(List<SlskdFile> files)
        {
            if (files == null || files.Count == 0 || files.Any(f => f == null || f.Size <= 0))
            {
                throw new DownloadClientException("Soulseek release has no usable file manifest");
            }

            var leaves = files.Select(f => SlskdPathSafety.Leaf(f.Filename)).ToList();
            if (leaves.Distinct(StringComparer.OrdinalIgnoreCase).Count() != leaves.Count)
            {
                throw new DownloadClientException("Soulseek files have colliding destination names");
            }

            // Also detects overflowing aggregate sizes before a remote side effect.
            files.Sum(f => f.Size);
        }

        private static bool SameFile(SlskdFile left, SlskdFile right) => left.Filename == right.Filename && left.Size == right.Size;

        private static bool OwnBatch(SlskdOwnedJob job, SlskdBatch batch)
        {
            return batch != null && batch.Id == job.Id && batch.Username == job.Username &&
                batch.Options?.Destination == job.Destination && batch.Transfers != null &&
                batch.Transfers.All(t => t != null && Guid.TryParse(t.Id, out _) && job.Files.Any(f => SameFile(f, t))) &&
                batch.Transfers.Select(t => t.Id).Distinct().Count() == batch.Transfers.Count &&
                batch.Transfers.Select(t => t.Filename).Distinct().Count() == batch.Transfers.Count;
        }

        private static void RememberTransfers(SlskdOwnedJob job, SlskdBatch batch)
        {
            foreach (var transfer in batch.Transfers)
            {
                var previous = job.Transfers.FirstOrDefault(t => t.Filename == transfer.Filename);
                if (previous != null && previous.Id != transfer.Id)
                {
                    throw new DownloadClientException("slskd transfer identity changed; refusing to adopt a replacement");
                }

                if (previous == null)
                {
                    job.Transfers.Add(transfer);
                }
            }
        }

        private static bool FullBatch(SlskdOwnedJob job, SlskdBatch batch) => OwnBatch(job, batch) &&
            batch.Transfers.Count == job.Files.Count && job.Files.All(f => batch.Transfers.Any(t => SameFile(f, t)));

        public override async Task<string> Download(RemoteBook remoteBook, IIndexer indexer)
        {
            var release = remoteBook.Release.Soulseek;
            if (release == null || SlskdProxy.NormalizeBaseUrl(release.BaseUrl) != Instance)
            {
                throw new DownloadClientException("Soulseek indexer and download client must use the same slskd Base URL");
            }

            if (Definition.Id <= 0 || string.IsNullOrWhiteSpace(release.Username))
            {
                throw new DownloadClientException("Save the slskd client and select a valid Soulseek user before downloading");
            }

            ValidateManifest(release.Files);
            await ValidateServerConfiguration();
            var id = Guid.NewGuid().ToString("D");
            var job = new SlskdOwnedJob
            {
                Id = id,
                ClientId = Definition.Id,
                BaseUrl = Instance,
                Username = release.Username,
                Title = remoteBook.Release.Title,
                Destination = "readarr/" + id,
                CompletedDownloadRoot = Settings.CompletedDownloadRoot,
                Files = release.Files.Select(f => new SlskdFile { Filename = f.Filename, Size = f.Size, Extension = f.Extension }).ToList()
            };
            OutputPath(job);
            var mappedRoot = _remotePathMappingService.RemapRemoteToLocal(new Uri(job.BaseUrl).Host, new OsPath(job.CompletedDownloadRoot));
            if (mappedRoot.IsEmpty || !mappedRoot.IsRooted || !mappedRoot.IsValid || !_diskProvider.FolderExists(mappedRoot.FullPath))
            {
                throw new DownloadClientException("slskd completed root is inaccessible; configure Remote Path Mappings before downloading");
            }

            await Gate.WaitAsync();
            try
            {
                _jobs.Save(job); // Durable ownership BEFORE a possibly ambiguous HTTP POST. Never automatically retry POST.
                try
                {
                    var result = await _proxy.EnqueueBatch(Settings, id, job.Username, job.Files, job.Destination);
                    job.EnqueueUncertain = false; // A response means this POST has finished inserting its batch.
                    if (!FullBatch(job, result?.Batch) || result.Failures == null || result.Failures.Count != 0)
                    {
                        job.Phase = "Failed";
                        job.Error = "slskd did not accept every selected file";
                        if (OwnBatch(job, result?.Batch))
                        {
                            job.Transfers = result.Batch.Transfers;
                        }

                        _jobs.Save(job);
                        await CancelKnown(job);
                        throw new DownloadClientException(job.Error);
                    }

                    job.Transfers = result.Batch.Transfers;
                    job.Phase = "Accepted";
                    _jobs.Save(job);
                    return id;
                }
                catch (SlskdHttpException ex) when (ex.IsDefinitiveEnqueueRejection)
                {
                    job.Phase = "Rejected";
                    job.EnqueueUncertain = false;
                    job.Error = "slskd rejected the enqueue (HTTP " + ex.StatusCode + "); no batch was created";
                    _jobs.Save(job);
                    throw new DownloadClientException(job.Error);
                }
                catch (Exception)
                {
                    // Preserve Prepared if POST outcome is unknown. A later poll recovers by batch ID and cancels it.
                    // In particular, do not replace a failed journal write with a successful enqueue result.
                    throw new DownloadClientException("slskd enqueue failed or was incomplete; ownership retained for recovery");
                }
            }
            finally
            {
                Gate.Release();
            }
        }

        private async Task CancelKnown(SlskdOwnedJob job)
        {
            var pending = false;
            foreach (var transfer in job.Transfers)
            {
                if (!Guid.TryParse(transfer.Id, out _) || !job.Files.Any(f => SameFile(f, transfer)))
                {
                    throw new DownloadClientException("Invalid persisted slskd transfer ownership");
                }

                await _proxy.RemoveTransfer(Settings, job.Username, transfer.Id);
                var remaining = await _proxy.GetTransfer(Settings, job.Username, transfer.Id);
                pending |= remaining != null && !remaining.Removed;
            }

            if (pending)
            {
                throw new DownloadClientException("slskd transfer removal is still pending; ownership retained for retry");
            }
        }

        public override IEnumerable<DownloadClientItem> GetItems()
        {
            Gate.Wait();
            try
            {
                return _jobs.Load(Definition.Id, Instance).Select(ReadItem).Where(i => i != null).ToList();
            }
            finally
            {
                Gate.Release();
            }
        }

        private DownloadClientItem ReadItem(SlskdOwnedJob job)
        {
            ValidateManifest(job.Files);
            var item = new DownloadClientItem
            {
                DownloadClientInfo = DownloadClientItemClientInfo.FromDownloadClient(this, false),
                DownloadId = job.Id,
                Title = job.Title,
                Category = "readarr",
                TotalSize = job.Files.Sum(f => f.Size),
                RemainingSize = job.Files.Sum(f => f.Size),
                OutputPath = OutputPath(job),
                Status = DownloadItemStatus.Downloading,
                CanBeRemoved = true,
                CanMoveFiles = true
            };
            try
            {
                if (job.Phase == "Rejected")
                {
                    item.Status = DownloadItemStatus.Failed;
                    item.Message = job.Error;
                    return item;
                }

                var removing = job.Phase == "Removing";
                var batch = _proxy.GetBatch(Settings, job.Id).GetAwaiter().GetResult();
                if (OwnBatch(job, batch))
                {
                    // Recover transfer IDs after a timeout/crash between POST and its journal update.
                    // Existing IDs must remain immutable; never adopt replacements in an accepted batch.
                    if (job.Phase == "Accepted" && (job.Transfers.Count != batch.Transfers.Count ||
                        job.Transfers.Any(t => !batch.Transfers.Any(b => b.Id == t.Id && SameFile(t, b)))))
                    {
                        job.Phase = "Failed";
                        job.Error = "slskd owned transfers are missing or changed";
                    }
                    else
                    {
                        RememberTransfers(job, batch);
                    }
                }
                else if (batch != null)
                {
                    job.Phase = "Failed";
                    job.Error = "slskd batch ownership did not match the saved manifest";
                }

                if (FullBatch(job, batch))
                {
                    job.EnqueueUncertain = false;
                }

                if (removing)
                {
                    if (!OwnBatch(job, batch) && job.Transfers.Count == 0)
                    {
                        throw new DownloadClientException("Cannot discard an uncertain slskd enqueue before its batch is recovered");
                    }

                    job.Phase = "Removing";
                    _jobs.Save(job);
                    CancelKnown(job).GetAwaiter().GetResult();
                    if (job.EnqueueUncertain)
                    {
                        throw new DownloadClientException("slskd POST outcome is still uncertain; retaining removal journal to recover later transfers");
                    }

                    _jobs.Delete(job.Id);
                    return null;
                }

                if (job.Phase != "Accepted" || !FullBatch(job, batch))
                {
                    job.Phase = "Failed";
                    job.Error = job.Error ?? "slskd enqueue is uncertain, incomplete, or its batch is missing";
                    _jobs.Save(job);
                    CancelKnown(job).GetAwaiter().GetResult();
                    item.Status = DownloadItemStatus.Failed;
                    item.Message = job.Error;
                    return item;
                }

                _jobs.Save(job);
                item.RemainingSize = batch.Transfers.Sum(t => Math.Max(0, t.Size - Math.Min(t.Size, Math.Max(0, t.BytesTransferred))));
                if (batch.Transfers.Any(t => t.IsFailure || (t.HasState("Completed") && !t.IsSuccess)))
                {
                    job.Phase = "Failed";
                    job.Error = "One or more selected Soulseek transfers failed";
                    _jobs.Save(job);
                    item.Status = DownloadItemStatus.Failed;
                    item.Message = job.Error;
                    CancelKnown(job).GetAwaiter().GetResult();
                }
                else if (batch.Transfers.All(t => t.IsSuccess))
                {
                    // slskd sets Succeeded before moving files. Never expose a completed job until the
                    // entire expected manifest is visible under this job's isolated mapped output directory.
                    var present = job.ReadyForImport || job.Files.All(f =>
                    {
                        var path = (item.OutputPath + new OsPath(SlskdPathSafety.Leaf(f.Filename))).FullPath;
                        return _diskProvider.FileExists(path) && _diskProvider.GetFileSize(path) == f.Size;
                    });
                    if (present && !job.ReadyForImport)
                    {
                        job.ReadyForImport = true;
                        _jobs.Save(job); // Latch readiness before the importer can move any files.
                    }

                    item.Status = present ? DownloadItemStatus.Completed : DownloadItemStatus.Downloading;
                    item.Message = present ? null : "Waiting for every selected file in the mapped slskd job directory";
                }
            }
            catch (Exception)
            {
                // Do not turn an unreachable/malformed/missing response into completion or lose ownership.
                item.Status = job.Phase == "Accepted" ? DownloadItemStatus.Downloading : DownloadItemStatus.Failed;
                item.Message = "Unable to verify slskd job; ownership retained for recovery";
            }

            return item;
        }

        public override void RemoveItem(DownloadClientItem item, bool deleteData)
        {
            Gate.Wait();
            try
            {
                var job = _jobs.Load(Definition.Id, Instance).SingleOrDefault(j => j.Id == item.DownloadId);
                if (job == null)
                {
                    throw new DownloadClientException("Cannot remove a slskd job not owned by this client");
                }

                if (job.Phase == "Rejected" && !job.EnqueueUncertain && job.Transfers.Count == 0)
                {
                    _jobs.Delete(job.Id);
                    return;
                }

                var batch = _proxy.GetBatch(Settings, job.Id).GetAwaiter().GetResult();
                if (OwnBatch(job, batch) && job.Phase != "Accepted")
                {
                    RememberTransfers(job, batch);
                }

                if (!OwnBatch(job, batch) && job.Transfers.Count == 0)
                {
                    throw new DownloadClientException("Cannot discard an uncertain slskd enqueue before its batch is recovered");
                }

                if (FullBatch(job, batch))
                {
                    job.EnqueueUncertain = false;
                }

                job.Phase = "Removing";
                _jobs.Save(job);
                CancelKnown(job).GetAwaiter().GetResult();
                if (job.EnqueueUncertain)
                {
                    throw new DownloadClientException("slskd POST outcome is still uncertain; retaining removal journal to recover later transfers");
                }

                _jobs.Delete(job.Id);

                // Intentionally never delete data: a remote/mapped directory can contain symlinks or
                // user-added files. Scoped transfer removal is the only destructive API used here.
            }
            finally
            {
                Gate.Release();
            }
        }

        public override DownloadClientInfo GetStatus() => new DownloadClientInfo
        {
            IsLocalhost = new Uri(Instance).IsLoopback,
            RemovesCompletedDownloads = false,
            OutputRootFolders = new List<OsPath>
            {
                _remotePathMappingService.RemapRemoteToLocal(new Uri(Instance).Host, new OsPath(Settings.CompletedDownloadRoot))
            }
        };

        protected override void Test(List<ValidationFailure> failures)
        {
            failures.AddRange(Settings.Validate().Errors);
            if (failures.Count != 0)
            {
                return;
            }

            try
            {
                _proxy.TestConnection(Settings).GetAwaiter().GetResult();
                ValidateServerConfiguration().GetAwaiter().GetResult();
                var root = GetStatus().OutputRootFolders.Single();
                if (root.IsEmpty || !root.IsRooted || !root.IsValid || !_diskProvider.FolderExists(root.FullPath))
                {
                    failures.Add(new ValidationFailure("CompletedDownloadRoot", "Completed directory is inaccessible to Readarr; configure Remote Path Mappings using the slskd URL host"));
                }
            }
            catch (DownloadClientException ex)
            {
                failures.Add(new ValidationFailure("CompletedDownloadRoot", ex.Message));
            }
            catch (Exception)
            {
                failures.Add(new ValidationFailure("BaseUrl", "Unable to validate slskd; verify URL and an Administrator API key (read access to /options is required)"));
            }
        }
    }
}
