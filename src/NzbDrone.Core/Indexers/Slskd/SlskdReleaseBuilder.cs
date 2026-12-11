using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Soulseek;

namespace NzbDrone.Core.Indexers.Slskd
{
    // Peer filenames are Soulseek paths, not local OS paths. Never use Path.GetDirectoryName here.
    public static class SlskdReleaseBuilder
    {
        private static readonly HashSet<string> EbookExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "epub", "mobi", "azw", "azw3", "pdf", "djvu", "fb2", "lit", "rtf", "txt", "cbz", "cbr"
        };

        private static readonly HashSet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mp3", "m4b", "m4a", "aac", "flac", "ogg", "opus", "wma", "wav"
        };

        private static readonly Regex GenericAudioFolder = new Regex(@"^(?:cd|disc|disk|part|chapter|track)[\s._-]*\d*$|^(?:audio(?:books?)?|books?|music|mp3|flac|m4b|chapters|tracks)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ChapterFile = new Regex(@"(?:^|[\s._-])(?:chapter|track|part)[\s._-]*\d+|^\d+(?:$|[\s._-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PartialFile = new Regex(@"(?:^|[\s._-])(?:sample|preview|excerpt)(?:$|[\s._-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool TryPath(string filename, out string directory, out string leaf)
        {
            directory = null;
            leaf = null;
            if (string.IsNullOrWhiteSpace(filename) || filename.Any(char.IsControl))
            {
                return false;
            }

            var normalized = filename.Replace('/', '\\');
            var parts = normalized.Split('\\');
            if (parts.Any(p => string.IsNullOrWhiteSpace(p) || p == "." || p == ".." || p.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|' }) >= 0))
            {
                return false;
            }

            leaf = parts.Last();
            directory = string.Join("\\", parts.Take(parts.Length - 1));
            return true;
        }

        public static string Extension(SlskdFile file)
        {
            if (file == null || file.Size <= 0 || !TryPath(file.Filename, out _, out var leaf))
            {
                return null;
            }

            // The filename is authoritative; never trust a peer's separate extension hint.
            var dot = leaf.LastIndexOf('.');
            return dot > 0 && dot < leaf.Length - 1 ? leaf.Substring(dot + 1).ToLowerInvariant() : null;
        }

        public static bool IsEbook(SlskdFile file) => EbookExtensions.Contains(Extension(file) ?? string.Empty);

        public static bool IsAudio(SlskdFile file) => AudioExtensions.Contains(Extension(file) ?? string.Empty);

        public static ReleaseInfo Ebook(string baseUrl, string username, SlskdFile file, DateTime discovered)
        {
            if (string.IsNullOrWhiteSpace(username) || !IsEbook(file) || !TryPath(file.Filename, out _, out var leaf))
            {
                return null;
            }

            return Create(baseUrl, username, new[] { file }, leaf.Substring(0, leaf.LastIndexOf('.')), Extension(file), discovered);
        }

        public static IEnumerable<ReleaseInfo> AudioDirectory(string baseUrl, string username, string directory, IEnumerable<SlskdFile> matchingFiles, IEnumerable<SlskdFile> directoryFiles, DateTime discovered)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(directory) || directoryFiles == null ||
                !TryPath(directory + "\\placeholder", out var normalizedDirectory, out _))
            {
                yield break;
            }

            var folderTitle = normalizedDirectory.Split('\\').Last();
            if (GenericAudioFolder.IsMatch(folderTitle) || PartialFile.IsMatch(folderTitle))
            {
                yield break;
            }

            var listed = directoryFiles.ToList();

            // An invalid, empty, or cross-directory manifest is not evidence of a complete folder.
            if (listed.Count == 0 || listed.Any(f => f == null || f.Size <= 0 || !TryPath(f.Filename, out var parent, out _) || parent != normalizedDirectory) ||
                listed.GroupBy(f => f.Filename, StringComparer.Ordinal).Any(g => g.Select(f => f.Size).Distinct().Count() != 1))
            {
                yield break;
            }

            var files = listed.Where(IsAudio).ToList();
            var hits = (matchingFiles ?? Enumerable.Empty<SlskdFile>()).Where(IsAudio).ToList();
            if (files.Count == 0 || hits.Count == 0 || hits.Any(hit => !files.Any(f => f.Filename == hit.Filename && f.Size == hit.Size)))
            {
                yield break;
            }

            // Don't turn preview-only directories into full books. A peer browse establishes directory
            // completeness, not bibliographic completeness (multi-disc books still require user review).
            if (files.Any(f => PartialFile.IsMatch(f.Filename.Split('\\', '/').Last())))
            {
                yield break;
            }

            foreach (var format in files.GroupBy(Extension).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                // Multiple encodings are alternatives, not extra chapters in one download.
                var uniqueFiles = format.GroupBy(f => f.Filename, StringComparer.Ordinal).Select(g => g.First()).ToList();
                var firstLeaf = uniqueFiles[0].Filename.Split('\\', '/').Last();
                var firstStem = firstLeaf.Substring(0, firstLeaf.LastIndexOf('.'));
                if (uniqueFiles.Count == 1 && ChapterFile.IsMatch(firstStem))
                {
                    // Even a browsed folder can contain only one shared chapter. Do not label it
                    // a whole book merely because no additional files were returned.
                    continue;
                }

                var release = Create(baseUrl, username, uniqueFiles, folderTitle, format.Key, discovered);
                if (release != null)
                {
                    yield return release;
                }
            }
        }

        private static ReleaseInfo Create(string baseUrl, string username, IEnumerable<SlskdFile> files, string title, string extension, DateTime discovered)
        {
            var manifest = files.GroupBy(f => f.Filename, StringComparer.Ordinal)
                .Select(g => g.First()).OrderBy(f => f.Filename, StringComparer.Ordinal)
                .Select(f => new SlskdFile { Filename = f.Filename, Size = f.Size, Extension = Extension(f) }).ToList();
            long size = 0;
            try
            {
                foreach (var file in manifest)
                {
                    size = checked(size + file.Size);
                }
            }
            catch (OverflowException)
            {
                return null;
            }

            // Length-prefixed binary fields avoid delimiter collisions. Identity is independent of
            // query, search ID, discovery time, response ordering, URL and credentials.
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                writer.Write(username);
                foreach (var file in manifest)
                {
                    writer.Write(file.Filename);
                    writer.Write(file.Size);
                }
            }

            using var sha = SHA256.Create();
            var hash = BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", string.Empty).ToLowerInvariant();
            return new ReleaseInfo
            {
                Guid = "slskd:" + hash,
                DownloadUrl = "slskd://release/" + hash,
                Title = title + " [" + extension.ToUpperInvariant() + "]",
                Size = size,
                Container = extension,
                Codec = AudioExtensions.Contains(extension) ? extension : null,

                // Soulseek exposes no publication/age metadata. This is discovery time, not book age.
                PublishDate = discovered,
                Soulseek = new SoulseekRelease { BaseUrl = baseUrl, Username = username, Files = manifest }
            };
        }
    }
}
