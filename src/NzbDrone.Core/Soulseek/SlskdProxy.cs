using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NzbDrone.Common.Http;

namespace NzbDrone.Core.Soulseek
{
    public class SlskdProxy : ISlskdProxy
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private readonly IHttpClient _httpClient;

        public SlskdProxy(IHttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public static string NormalizeBaseUrl(string value)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            {
                throw new ArgumentException("slskd Base URL must be an HTTP(S) URL without credentials, query or fragment");
            }

            return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        }

        private static string Segment(string value) => Uri.EscapeDataString(value ?? throw new ArgumentNullException(nameof(value)));

        private async Task<HttpResponse> Send(ISlskdSettings settings, string path, HttpMethod method, object body = null, bool allowMissing = false)
        {
            var request = new HttpRequest(NormalizeBaseUrl(settings.BaseUrl) + "/api/v0/" + path)
            {
                Method = method,
                RequestTimeout = TimeSpan.FromSeconds(30),
                AllowAutoRedirect = false,
                LogHttpError = false,
                LogResponseContent = false,
                SuppressHttpError = true,
                ContentSummary = "slskd request"
            };
            request.Headers.Set("X-API-Key", settings.ApiKey);
            request.Headers.Accept = "application/json";
            if (body != null)
            {
                request.Headers.ContentType = "application/json";
                request.SetContent(JsonSerializer.Serialize(body, JsonOptions));
            }

            HttpResponse response;
            try
            {
                response = await _httpClient.ExecuteAsync(request);
            }
            catch (Exception)
            {
                // Never propagate transport exceptions containing request headers or response bodies.
                throw new InvalidOperationException("slskd request failed; verify connectivity and authentication");
            }

            if (allowMissing && response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300)
            {
                throw new SlskdHttpException((int)response.StatusCode);
            }

            return response;
        }

        private static T Read<T>(HttpResponse response) => JsonSerializer.Deserialize<T>(response.Content, JsonOptions) ?? throw new InvalidOperationException("slskd returned an empty response");

        public async Task TestConnection(ISlskdSettings settings) => await Send(settings, "session", HttpMethod.Get);

        // Settings/callers use seconds. slskd passes this wire value to Soulseek.NET
        // as milliseconds; small second-valued integers end searches before peers reply.
        public async Task<SlskdSearch> CreateSearch(ISlskdSettings settings, string query, int timeoutSeconds) =>
            Read<SlskdSearch>(await Send(settings, "searches", HttpMethod.Post, new { searchText = query, searchTimeout = Math.Clamp(timeoutSeconds, 5, 120) * 1000 }));
        public async Task<SlskdSearch> GetSearch(ISlskdSettings settings, string id) => Read<SlskdSearch>(await Send(settings, "searches/" + Segment(id), HttpMethod.Get));
        public async Task<List<SlskdResponse>> GetResponses(ISlskdSettings settings, string id) => Read<List<SlskdResponse>>(await Send(settings, "searches/" + Segment(id) + "/responses", HttpMethod.Get));
        public async Task StopSearch(ISlskdSettings settings, string id) => await Send(settings, "searches/" + Segment(id), HttpMethod.Put);
        public async Task DeleteSearch(ISlskdSettings settings, string id) => await Send(settings, "searches/" + Segment(id), HttpMethod.Delete, allowMissing: true);

        public async Task<List<SlskdFile>> BrowseDirectory(ISlskdSettings settings, string username, string directory)
        {
            var response = await Send(settings, "users/" + Segment(username) + "/directory", HttpMethod.Post, new { directory });
            var directories = Read<List<DirectoryResponse>>(response);

            // Directory replies contain leaf names, unlike search replies. Only return the requested directory.
            return directories.Where(d => string.Equals(d.Name?.Replace('/', '\\').TrimEnd('\\'), directory.Replace('/', '\\').TrimEnd('\\'), StringComparison.Ordinal))
                .SelectMany(d => d.Files ?? new List<SlskdFile>()).Select(f => new SlskdFile
                {
                    Filename = directory.TrimEnd('/', '\\') + "\\" + f.Filename,
                    Size = f.Size,
                    Extension = f.Extension
                }).ToList();
        }

        public async Task<SlskdEnqueueResult> EnqueueBatch(ISlskdSettings settings, string id, string username, List<SlskdFile> files, string destination) =>
            Read<SlskdEnqueueResult>(await Send(settings, "transfers/downloads/batches", HttpMethod.Post, new
            {
                id,
                username,
                files = files.Select(f => new { f.Filename, f.Size }),
                options = new { destination }
            }));

        public async Task<SlskdBatch> GetBatch(ISlskdSettings settings, string id)
        {
            var response = await Send(settings, "transfers/downloads/batches/" + Segment(id), HttpMethod.Get, allowMissing: true);
            return response == null ? null : Read<SlskdBatch>(response);
        }

        public async Task RemoveTransfer(ISlskdSettings settings, string username, string transferId) =>
            await Send(settings, "transfers/downloads/" + Segment(username) + "/" + Segment(transferId) + "?remove=true", HttpMethod.Delete, allowMissing: true);

        public async Task<SlskdTransfer> GetTransfer(ISlskdSettings settings, string username, string transferId)
        {
            var response = await Send(settings, "transfers/downloads/" + Segment(username) + "/" + Segment(transferId), HttpMethod.Get, allowMissing: true);
            return response == null ? null : Read<SlskdTransfer>(response);
        }

        public async Task<SlskdDownloadConfiguration> GetDownloadConfiguration(ISlskdSettings settings)
        {
            using var document = JsonDocument.Parse((await Send(settings, "options", HttpMethod.Get)).Content);
            return new SlskdDownloadConfiguration
            {
                DownloadsRoot = document.RootElement.GetProperty("directories").GetProperty("downloads").GetString(),
                Subdirectory = document.RootElement.GetProperty("transfers").GetProperty("download").GetProperty("destination").GetProperty("subdirectory").GetString()
            };
        }

        public class DirectoryResponse
        {
            public string Name { get; set; }
            public List<SlskdFile> Files { get; set; }
        }
    }
}
