using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.DecisionEngine.Specifications.Search
{
    // Audio shared under a music/album folder is negative evidence: a music album named after the
    // requested book (Tangerine Dream's "Franz Kafka - The Castle", Eastgate 065CD) must stay
    // rejected. A book/author folder name alone is never enough to overcome that, so each rule
    // below requires a signal that music releases do not normally carry.
    public class SlskdMusicDirectorySpecification : IDecisionEngineSpecification
    {
        private static readonly string[] AudioExtensions = { ".mp3", ".m4b", ".m4a", ".flac", ".ogg", ".opus", ".aac", ".wma", ".wav" };

        // .m4b is an audiobook-only container; music is not distributed in it.
        private static readonly string[] AudiobookOnlyExtensions = { ".m4b" };

        // Containers that hold a single chapter. FLAC is a lossless music master format and is
        // deliberately absent: chapter numbering alone must never rescue a lossless album.
        private static readonly string[] ChapterContainerExtensions = { ".mp3", ".m4a", ".m4b", ".aac", ".opus", ".wma", ".wav", ".ogg" };

        private static readonly Regex BraceTagRegex = new Regex(@"\{([^{}]+)\}", RegexOptions.Compiled);

        // "disc"/"cd" are deliberately absent: albums number their discs that way.
        private static readonly Regex ChapterRegex = new Regex(@"\b(?:chapter|chap|ch|part|pt)\s*[._-]?\s*\d{1,3}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UnabridgedRegex = new Regex(@"\bun[\s._-]*abridged\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Packaging words that show up in braces on music releases rather than a narrator name.
        private static readonly string[] MusicTagWords =
        {
            "remaster", "deluxe", "edition", "bonus", "mono", "stereo", "flac", "mp3", "aac", "m4a", "cd", "disc", "disk",
            "ep", "lp", "single", "promo", "digital", "version", "expanded", "anniversary", "hires", "bit", "compilation",
            "soundtrack", "ost", "track", "album", "remix"
        };

        public SpecificationPriority Priority => SpecificationPriority.Default;
        public RejectionType Type => RejectionType.Permanent;

        public Decision IsSatisfiedBy(RemoteBook remoteBook, SearchCriteriaBase searchCriteria)
        {
            if (remoteBook.Release.DownloadProtocol != DownloadProtocol.Soulseek || remoteBook.Release.Soulseek?.Files == null)
            {
                return Decision.Accept();
            }

            var authorName = KnownAuthorName(remoteBook, searchCriteria);

            foreach (var file in remoteBook.Release.Soulseek.Files)
            {
                if (string.IsNullOrWhiteSpace(file.Filename) || !AudioExtensions.Contains(Path.GetExtension(file.Filename), StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var segments = file.Filename.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

                if (segments.Length == 0)
                {
                    continue;
                }

                var fileName = segments.Last().Trim();
                var folders = segments.SkipLast(1).Select(f => f.Trim().ToLowerInvariant()).ToList();
                var musicFolder = folders.Any(f => f == "music" || f == "albums" || f == "soundtracks");
                var audiobookFolder = folders.Any(f => f == "audiobook" || f == "audiobooks" || f == "audio books" || f == "spoken word");

                if (musicFolder && !audiobookFolder && !HasAudiobookEvidence(fileName, folders, authorName))
                {
                    return Decision.Reject("Soulseek audio is shared in a music/album directory without audiobook identification; requires manual review");
                }
            }

            return Decision.Accept();
        }

        private static bool HasAudiobookEvidence(string fileName, List<string> folders, string authorName)
        {
            var extension = Path.GetExtension(fileName);

            if (AudiobookOnlyExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }

            // {Narrator} braces on the file or its album folder, e.g. "The Castle {Allan Corduner}.mp3".
            var leafFolder = folders.LastOrDefault() ?? string.Empty;

            if (HasNarratorTag(fileName) || HasNarratorTag(leafFolder))
            {
                return true;
            }

            // An explicit "unabridged" marker anywhere in the shared path.
            var path = string.Join(" ", folders) + " " + fileName;

            if (UnabridgedRegex.IsMatch(path))
            {
                return true;
            }

            if (!HasAuthorFolder(folders, authorName))
            {
                return false;
            }

            // Chapter-numbered file sets under an author-named folder, e.g.
            // "Music/Franz Kafka/The Castle/Chapter 03.mp3". Bare track numbers are not accepted
            // because music albums use them too.
            return ChapterContainerExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) &&
                   ChapterRegex.IsMatch(Path.GetFileNameWithoutExtension(fileName));
        }

        private static bool HasNarratorTag(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            foreach (Match match in BraceTagRegex.Matches(value))
            {
                var tag = match.Groups[1].Value.Trim();

                if (tag.Length < 3 || tag.Any(char.IsDigit) || !tag.Any(char.IsLetter))
                {
                    continue;
                }

                if (MusicTagWords.Any(w => tag.Contains(w, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private static bool HasAuthorFolder(List<string> folders, string authorName)
        {
            var author = NormalizeWords(authorName);

            if (author.Length < 4)
            {
                return false;
            }

            return folders.Any(f => ContainsWords(NormalizeWords(f), author));
        }

        private static bool ContainsWords(string haystack, string needle)
        {
            return (" " + haystack + " ").Contains(" " + needle + " ", StringComparison.Ordinal);
        }

        private static string KnownAuthorName(RemoteBook remoteBook, SearchCriteriaBase searchCriteria)
        {
            if (!string.IsNullOrWhiteSpace(remoteBook.ParsedBookInfo?.AuthorName))
            {
                return remoteBook.ParsedBookInfo.AuthorName;
            }

            if (!string.IsNullOrWhiteSpace(remoteBook.Author?.Name))
            {
                return remoteBook.Author.Name;
            }

            return searchCriteria?.Author?.Name;
        }

        private static string NormalizeWords(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var decomposed = value.Normalize(NormalizationForm.FormD);
            var builder = new StringBuilder(decomposed.Length);

            foreach (var c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    builder.Append(c);
                }
            }

            return Regex.Replace(builder.ToString().ToLowerInvariant(), @"[^\p{L}\p{Nd}]+", " ").Trim();
        }
    }
}
