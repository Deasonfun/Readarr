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
        private static readonly Regex TagWordRegex = new Regex(@"[\p{L}]+", RegexOptions.Compiled);

        // "(narrator)", "[unabridged]" — an annotation about the credit, not part of the name, so
        // it must not consume one of the name's word slots.
        private static readonly Regex RoleAnnotationRegex = new Regex(@"\([^()]*\)|\[[^\[\]]*\]", RegexOptions.Compiled);

        // "Read by Allan Corduner", "Narrated by ...", "Narrator: ..." — an explicit narrator
        // credit. "Performed by" is deliberately absent: it is standard music-credit wording for
        // the artist-album relationship, not audiobook evidence. The word boundary keeps
        // "{Narrators}" from matching the prefix of "narrators". A cue declares the credit, but
        // the name it introduces still has to pass the denylist and name-shape gates (see
        // IsNarratorTag); case, name particles and several narrators are all fine.
        private static readonly Regex NarratorCueRegex = new Regex(@"^\s*(?:(?:read|narrated)\s+by|narrator\b\s*[:\-]?)\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Words that annotate a credit but are not part of a person's name.
        private static readonly string[] NarratorRoleWords = { "narrator", "narrators", "narrated", "read", "by", "unabridged", "abridged", "audiobook", "audiobooks" };

        // Separates the names in a multi-narrator credit ("Allan Corduner and Simon Vance").
        private static readonly Regex NameSeparatorRegex = new Regex(@"\s*(?:,|;|&|\+|\band\b|\bwith\b)\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly string[] MusicFolderNames = { "music", "albums", "soundtracks" };
        private static readonly string[] AudiobookFolderNames = { "audiobook", "audiobooks", "audio books", "spoken word" };

        // Packaging/container folders sit between the album folder and the files, so a bare
        // narrator tag above them still counts: "The Castle {Allan Corduner}/Disc 1 of 2/01.mp3".
        // The predicate covers disc/part/volume numbering (with "of N" totals, "N-M" ranges and
        // spelled-out ordinals), format and quality folders ("MP3", "FLAC", "M4B", "320", "V0",
        // "VBR") and track groupings ("Tracks"). Anchored with literal prefixes, character classes
        // and bounded quantifiers only, so there is no backtracking exposure.
        private static readonly Regex ContainerFolderRegex = new Regex(@"^(?:(?:cd|disc|disk|dvd|part|pt|book|volume|vol)\s*[-_.]?\s*(?:\d{1,3}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)(?:\s*-\s*\d{1,3})?(?:\s*of\s*\d{1,3})?|mp3|flac|m4a|m4b|ogg|opus|aac|wma|wav|alac|ape|vbr|v[0-9]|\d{1,3}|tracks?)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // "disc"/"cd" are deliberately absent: albums number their discs that way.
        private static readonly Regex ChapterRegex = new Regex(@"\b(?:chapter|chap|ch|part|pt)\s*[._-]?\s*\d{1,3}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UnabridgedRegex = new Regex(@"\bun[\s._-]*abridged\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Packaging/edition words that show up in braces on music releases rather than a narrator
        // name. Matched as whole words: a substring match rejected genuine names such as
        // "Stephen Fry" (which contains "ep"). This list is the discriminator for narrator tags —
        // bare ones and the credited remainder of cued ones alike — so it is curated from observed
        // scene/packaging vocabulary rather than a few examples — every entry exists because a
        // music release plausible enough to be confused with the requested book used it.
        private static readonly HashSet<string> MusicTagWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "remaster", "remastered", "deluxe", "edition", "bonus", "mono", "stereo", "flac", "mp3", "aac", "m4a", "cd", "disc", "disk",
            "ep", "lp", "single", "promo", "digital", "version", "expanded", "anniversary", "hires", "bit", "compilation",
            "soundtrack", "ost", "track", "tracks", "album", "remix", "mix", "vinyl", "live", "demo", "sessions", "bootleg",
            "acoustic", "instrumental", "instrumentals", "reissue", "sampler", "edit", "karaoke", "outtakes", "performed",
            "box", "set", "import", "press", "broadcast", "audience", "recording", "recordings", "rip", "release", "releases",
            "quality", "volume", "vol", "part", "pt", "various", "artists", "variousartists", "va", "gatefold", "retail", "copy",
            "cover", "covers", "anthology", "collection", "complete", "soundboard", "lossless", "original", "special", "full",
            "greatest", "hits", "unreleased", "remasters", "alternate", "alternative", "bonustrack", "web", "hi", "res"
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
                var folders = segments.SkipLast(1).Select(f => f.Trim()).ToList();
                var musicFolder = folders.Any(f => MusicFolderNames.Contains(f, StringComparer.OrdinalIgnoreCase));
                var audiobookFolder = folders.Any(f => AudiobookFolderNames.Contains(f, StringComparer.OrdinalIgnoreCase));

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

            // An explicit "unabridged" marker anywhere in the shared path.
            var path = string.Join(" ", folders) + " " + fileName;

            if (UnabridgedRegex.IsMatch(path))
            {
                return true;
            }

            // Chapter-numbered file sets under an author-named folder, e.g.
            // "Music/Franz Kafka/The Castle/Chapter 03.mp3". Bare track numbers are not accepted
            // because music albums use them too.
            if (HasAuthorFolder(folders, authorName) &&
                ChapterContainerExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) &&
                ChapterRegex.IsMatch(Path.GetFileNameWithoutExtension(fileName)))
            {
                return true;
            }

            // {Narrator} braces, e.g. "The Castle {Allan Corduner}.mp3".
            // Rule: a bare (uncued) tag is trusted on a folder whenever no non-container folder
            // exists beneath it — every folder between the tagged folder and the files is
            // packaging (a disc/part folder, a format/quality folder, a track grouping; see
            // ContainerFolderRegex). Per-disc and per-volume layouts therefore need no special
            // casing and the container shapes never have to be enumerated to find "the album
            // folder": the tagged folder is trusted exactly when only packaging separates it from
            // the files, e.g. "Music/Franz Kafka/The Castle {Allan Corduner}/Disc 1 of 2/01.mp3".
            // Folders above that line are share-root/genre/library decoration — "{Various
            // Artists}", "{My Music}", "{To Sort}" — which say nothing about narration, so a bare
            // tag there does not count; only an explicitly cued tag ("Read by ...") does. Without
            // that split, scanning every segment would accept a pure Tangerine Dream album sitting
            // under a decorated share root.
            if (HasNarratorTag(fileName, allowBareName: true))
            {
                return true;
            }

            // Walk upwards from the leaf, remembering whether any non-packaging folder has been
            // passed: a tag at this level gets the bare-name trust only while nothing beneath it
            // is a real (non-container) folder.
            var nonPackagingBelow = false;

            for (var i = folders.Count - 1; i >= 0; i--)
            {
                if (HasNarratorTag(folders[i], allowBareName: !nonPackagingBelow))
                {
                    return true;
                }

                nonPackagingBelow |= !ContainerFolderRegex.IsMatch(folders[i]);
            }

            return false;
        }

        private static bool HasNarratorTag(string value, bool allowBareName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            return BraceTagRegex.Matches(value).Cast<Match>().Any(m => IsNarratorTag(m.Groups[1].Value, allowBareName));
        }

        // A brace tag counts as a narrator credit when it is explicitly cued ("Read by ...") or,
        // where the bare name is trusted (the file name, or a folder with no non-container folder
        // beneath it), when it is name-shaped: two or three words per narrator, no digits, and no
        // packaging vocabulary. Case is not part of the test — scene folder names are frequently
        // lower case ("{allan corduner}") and the denylist, not the capitalisation, does the
        // discriminating. A cued tag is not exempt from those gates: the credit it declares still
        // has to survive the denylist and the name-shape test, so "{Read by Various Artists}" is
        // rejected exactly like the bare "{Various Artists}" and a cue cannot short-circuit around
        // the packaging checks.
        private static bool IsNarratorTag(string rawTag, bool allowBareName)
        {
            var tag = rawTag.Trim();

            if (tag.Length < 3 || tag.Any(char.IsDigit) || !tag.Any(char.IsLetter))
            {
                return false;
            }

            var cue = NarratorCueRegex.Match(tag);

            // The release declared the credit outright, so case, particles and multi-narrator
            // credits need no extra allowance — but the credited name still has to pass the same
            // denylist and name-shape gates as a bare name.
            if (cue.Success)
            {
                var credit = tag.Substring(cue.Length).Trim();

                return !IsMusicDescriptor(credit) && IsNameShaped(credit);
            }

            if (!allowBareName || IsMusicDescriptor(tag))
            {
                return false;
            }

            return IsNameShaped(tag);
        }

        private static bool IsNameShaped(string tag)
        {
            var unannotated = RoleAnnotationRegex.Replace(tag, " ");

            var names = NameSeparatorRegex.Split(unannotated)
                .Select(RemoveRoleWords)
                .Where(n => n.Length > 0)
                .ToList();

            if (names.Count == 0)
            {
                return false;
            }

            // Every name in a multi-narrator credit must be a full name; a bare single word is
            // never enough on its own ("{Unsorted}" is not a person).
            return names.All(n =>
            {
                var count = TagWordRegex.Matches(n).Count;
                return count >= 2 && count <= 3;
            });
        }

        private static string RemoveRoleWords(string value)
        {
            var words = TagWordRegex.Matches(value).Cast<Match>()
                .Select(m => m.Value)
                .Where(w => !NarratorRoleWords.Contains(w, StringComparer.OrdinalIgnoreCase));

            return string.Join(" ", words);
        }

        private static bool IsMusicDescriptor(string tag)
        {
            var words = TagWordRegex.Matches(tag).Cast<Match>().Select(m => m.Value.ToLowerInvariant()).ToList();

            if (words.Count == 0)
            {
                return false;
            }

            if (words.Any(MusicTagWords.Contains))
            {
                return true;
            }

            // "Hi-Res" tokenises to "hi"/"res"; compare the joined form against hyphenless entries.
            return MusicTagWords.Contains(string.Concat(words));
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
