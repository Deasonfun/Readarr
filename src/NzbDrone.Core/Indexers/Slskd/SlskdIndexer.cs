using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentValidation.Results;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Soulseek;
using NzbDrone.Core.ThingiProvider;

namespace NzbDrone.Core.Indexers.Slskd
{
    public class SlskdIndexer : IndexerBase<SlskdIndexerSettings>
    {
        private readonly ISlskdProxy _proxy;

        public SlskdIndexer(ISlskdProxy proxy, IIndexerStatusService indexerStatusService, IConfigService configService, IParsingService parsingService, Logger logger)
            : base(indexerStatusService, configService, parsingService, logger)
        {
            _proxy = proxy;
        }

        public override string Name => "slskd";
        public override DownloadProtocol Protocol => DownloadProtocol.Soulseek;
        public override bool SupportsRss => false;
        public override bool SupportsSearch => true;
        public override ProviderMessage Message => new ProviderMessage("Search only. Review audiobook folders before grabbing: directory browsing cannot verify multi-disc or bibliographic completeness. Release age is discovery time, not publication time. Automatic search is disabled by default.", ProviderMessageType.Warning);

        protected virtual TimeSpan SearchBudget => TimeSpan.FromSeconds(Math.Clamp(Settings.SearchTimeout, 5, 120));
        protected virtual TimeSpan PollInterval => TimeSpan.FromMilliseconds(250);
        protected virtual TimeSpan CleanupBudget => TimeSpan.FromSeconds(2);

        public override IEnumerable<ProviderDefinition> DefaultDefinitions
        {
            get
            {
                yield return new IndexerDefinition
                {
                    Name = Name,
                    Implementation = GetType().Name,
                    Settings = new SlskdIndexerSettings(),
                    EnableRss = false,
                    EnableAutomaticSearch = false,
                    EnableInteractiveSearch = true
                };
            }
        }

        public override Task<IList<ReleaseInfo>> FetchRecent() => Task.FromResult<IList<ReleaseInfo>>(Array.Empty<ReleaseInfo>());

        public override Task<IList<ReleaseInfo>> Fetch(BookSearchCriteria searchCriteria)
        {
            return Search(searchCriteria.AuthorQuery + " " + searchCriteria.BookQuery);
        }

        public override Task<IList<ReleaseInfo>> Fetch(AuthorSearchCriteria searchCriteria)
        {
            return Search(searchCriteria.AuthorQuery);
        }

        public override HttpRequest GetDownloadRequest(string link)
        {
            throw new NotSupportedException("Soulseek releases must be sent to the slskd download client, not downloaded over HTTP.");
        }

        private async Task<IList<ReleaseInfo>> Search(string query)
        {
            var releases = new List<ReleaseInfo>();
            var responses = new List<SlskdResponse>();
            var clock = Stopwatch.StartNew();
            var discovered = DateTime.UtcNow;
            string searchId = null;
            var stopAttempted = false;
            try
            {
                // Readarr query properties are URL-style '+' separated, slskd expects words.
                query = string.Join(" ", query.Replace('+', ' ').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                if (query.Length == 0)
                {
                    return CleanupReleases(releases);
                }

                // Reserve a quarter of the wall-clock budget for complete directory manifests.
                var pollBudget = TimeSpan.FromTicks(SearchBudget.Ticks * 3 / 4);
                var create = _proxy.CreateSearch(Settings, query, Math.Max(5, (int)pollBudget.TotalSeconds));
                SlskdSearch search;
                try
                {
                    search = await WithinBudget(create, clock);
                }
                catch
                {
                    // The proxy contract has no cancellation token. If creation finishes late, its
                    // returned ID must still be stopped/deleted instead of leaking a remote search.
                    _ = CleanupLateSearch(create);
                    throw;
                }

                searchId = search?.Id;
                if (string.IsNullOrWhiteSpace(searchId))
                {
                    throw new InvalidOperationException("slskd did not return a search ID.");
                }

                while (true)
                {
                    responses = await WithinBudget(_proxy.GetResponses(Settings, searchId), clock) ?? new List<SlskdResponse>();
                    if (search.IsComplete || clock.Elapsed >= pollBudget)
                    {
                        break;
                    }

                    var delay = pollBudget - clock.Elapsed;
                    if (delay <= TimeSpan.Zero)
                    {
                        break;
                    }

                    await Task.Delay(delay < PollInterval ? delay : PollInterval);
                    if (clock.Elapsed >= pollBudget)
                    {
                        break;
                    }

                    search = await WithinBudget(_proxy.GetSearch(Settings, searchId), clock);
                    if (search == null)
                    {
                        throw new InvalidOperationException("slskd returned no search state.");
                    }
                }

                // slskd may buffer the response array until the search completes/stops, even
                // while its counters show peers/files. Flush before taking the final snapshot;
                // stopping only in finally would publish results immediately before deleting them.
                stopAttempted = true;
                try
                {
                    await WithinBudget(_proxy.StopSearch(Settings, searchId).WaitAsync(CleanupBudget), clock);
                }
                catch (Exception)
                {
                    _logger.Debug("Unable to stop the slskd search before taking its final snapshot.");
                }

                // Stop acknowledges cancellation before result persistence necessarily finishes.
                // Counters can be populated while /responses is still empty, so allow the
                // remaining wall-clock budget for that final snapshot to become visible.
                while (true)
                {
                    responses = await WithinBudget(_proxy.GetResponses(Settings, searchId), clock) ?? responses;
                    if (search.IsComplete && (search.ResponseCount == 0 || responses.Count > 0))
                    {
                        break;
                    }

                    var remaining = SearchBudget - clock.Elapsed;
                    if (remaining <= TimeSpan.Zero)
                    {
                        break;
                    }

                    await Task.Delay(remaining < PollInterval ? remaining : PollInterval);
                    if (clock.Elapsed >= SearchBudget)
                    {
                        break;
                    }

                    search = await WithinBudget(_proxy.GetSearch(Settings, searchId), clock) ?? search;
                }

                _logger.Info("slskd search received {0} peer responses containing {1} public files.", responses.Count, responses.Sum(r => r?.Files?.Count ?? 0));

                var limit = Math.Clamp(Settings.ResultLimit ?? 1000, 1, 1000);
                var browseFailed = false;

                // Files is the public/unlocked collection. LockedFiles is deliberately not part of
                // our proxy contract and must never be merged into this collection by the proxy.
                var peers = responses.Where(r => r != null && !string.IsNullOrWhiteSpace(r.Username))
                    .GroupBy(r => r.Username, StringComparer.Ordinal);
                foreach (var peer in peers)
                {
                    var files = peer.SelectMany(r => r.Files ?? new List<SlskdFile>()).ToList();
                    if (Settings.MediaType != SlskdMediaType.Audiobook)
                    {
                        foreach (var file in files.Where(SlskdReleaseBuilder.IsEbook))
                        {
                            var release = SlskdReleaseBuilder.Ebook(Settings.BaseUrl, peer.Key, file, discovered);
                            if (release != null)
                            {
                                releases.Add(release);
                            }
                        }
                    }

                    if (Settings.MediaType != SlskdMediaType.Ebook)
                    {
                        var folders = files.Where(SlskdReleaseBuilder.IsAudio).GroupBy(file =>
                        {
                            SlskdReleaseBuilder.TryPath(file.Filename, out var directory, out _);
                            return directory;
                        }, StringComparer.Ordinal).Where(folder => !string.IsNullOrWhiteSpace(folder.Key));
                        foreach (var folder in folders)
                        {
                            if (clock.Elapsed >= SearchBudget || releases.Select(r => r.Guid).Distinct().Count() >= limit)
                            {
                                break;
                            }

                            try
                            {
                                var manifest = await WithinBudget(_proxy.BrowseDirectory(Settings, peer.Key, folder.Key), clock);
                                releases.AddRange(SlskdReleaseBuilder.AudioDirectory(Settings.BaseUrl, peer.Key, folder.Key, folder, manifest, discovered));
                            }
                            catch (Exception)
                            {
                                browseFailed = true;
                                _logger.Debug("Unable to verify a Soulseek directory; skipping incomplete audiobook result.");
                            }
                        }
                    }

                    if (releases.Select(r => r.Guid).Distinct().Count() >= limit)
                    {
                        break;
                    }
                }

                // Individual peers can time out or deny a directory browse while
                // slskd itself returns usable, verified releases. Do not put the
                // whole indexer into cooldown and block those successful results.
                if (browseFailed && releases.Count == 0)
                {
                    _indexerStatusService.RecordFailure(Definition.Id);
                }
                else
                {
                    _indexerStatusService.RecordSuccess(Definition.Id);
                }
            }
            catch (Exception ex)
            {
                RecordFailure(ex);

                // Do not log proxy exception messages: a remote endpoint may echo credentials.
                _logger.Warn("slskd search failed ({0}).", ex.GetType().Name);
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(searchId))
                {
                    await CleanupSearch(searchId, !stopAttempted);
                }
            }

            var result = CleanupReleases(releases).Take(Math.Clamp(Settings.ResultLimit ?? 1000, 1, 1000)).ToList();
            _logger.Info("slskd search produced {0} releases.", result.Count);
            return result;
        }

        private async Task WithinBudget(Task task, Stopwatch clock)
        {
            var remaining = SearchBudget - clock.Elapsed;
            await task.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromTicks(1));
        }

        private async Task<T> WithinBudget<T>(Task<T> task, Stopwatch clock)
        {
            var remaining = SearchBudget - clock.Elapsed;

            // WaitAsync bounds the caller even if a peer or proxy ignores network timeouts.
            return await task.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromTicks(1));
        }

        private async Task CleanupLateSearch(Task<SlskdSearch> create)
        {
            try
            {
                var search = await create;
                if (!string.IsNullOrWhiteSpace(search?.Id))
                {
                    await CleanupSearch(search.Id);
                }
            }
            catch (Exception)
            {
                _logger.Debug("Unable to clean up a late slskd search.");
            }
        }

        private async Task CleanupSearch(string searchId, bool stop = true)
        {
            // Separate attempts: a failed stop must not prevent deletion. Cleanup has a small,
            // independent bound and must never turn successful results into an indexer failure.
            try
            {
                if (stop)
                {
                    await _proxy.StopSearch(Settings, searchId).WaitAsync(CleanupBudget);
                }
            }
            catch (Exception)
            {
                _logger.Debug("Unable to stop slskd search during cleanup.");
            }

            try
            {
                await _proxy.DeleteSearch(Settings, searchId).WaitAsync(CleanupBudget);
            }
            catch (Exception)
            {
                _logger.Debug("Unable to delete slskd search during cleanup.");
            }
        }

        private void RecordFailure(Exception exception)
        {
            if (exception is HttpRequestException || (exception is WebException web &&
                (web.Status == WebExceptionStatus.ConnectFailure || web.Status == WebExceptionStatus.NameResolutionFailure)))
            {
                _indexerStatusService.RecordConnectionFailure(Definition.Id);
            }
            else
            {
                _indexerStatusService.RecordFailure(Definition.Id);
            }
        }

        protected override async Task Test(List<ValidationFailure> failures)
        {
            try
            {
                // GET /session, no body and no search. Empty search results are not a failure.
                await _proxy.TestConnection(Settings).WaitAsync(SearchBudget);
                _indexerStatusService.RecordSuccess(Definition.Id);
            }
            catch (Exception ex)
            {
                RecordFailure(ex);
                failures.Add(new ValidationFailure("BaseUrl", "Unable to connect to slskd. Check the URL, API key and slskd permissions."));
            }
        }
    }
}
