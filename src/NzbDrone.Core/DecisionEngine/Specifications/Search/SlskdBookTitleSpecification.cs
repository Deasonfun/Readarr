using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.DecisionEngine.Specifications.Search
{
    // A series name in a peer filename is not evidence that it is the requested
    // volume. Be conservative for single-book Soulseek acquisition; an ambiguous
    // result remains visible in interactive search for deliberate manual review.
    public class SlskdBookTitleSpecification : IDecisionEngineSpecification
    {
        // Audiobook packaging words that peers append to a folder name without changing the title.
        private static readonly Regex AudiobookMarkerRegex = new Regex(@"\b(?:unabridged|abridged|audiobooks?|audio\s+books?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public SpecificationPriority Priority => SpecificationPriority.Default;
        public RejectionType Type => RejectionType.Permanent;

        public Decision IsSatisfiedBy(RemoteBook remoteBook, SearchCriteriaBase searchCriteria)
        {
            if (remoteBook.Release.DownloadProtocol != DownloadProtocol.Soulseek ||
                searchCriteria is not BookSearchCriteria criteria || string.IsNullOrWhiteSpace(criteria.BookTitle))
            {
                return Decision.Accept();
            }

            var expected = Normalize(criteria.BookTitle);
            var title = Normalize(remoteBook.Release.Title);
            var author = Normalize(criteria.Author?.Name);
            var words = author.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var reversedAuthor = words.Length > 1
                ? words.Last() + " " + string.Join(" ", words.Take(words.Length - 1))
                : author;

            foreach (var name in new[] { author, reversedAuthor }.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
            {
                if (title.StartsWith(name + " ", StringComparison.Ordinal))
                {
                    title = title.Substring(name.Length + 1);
                }

                if (title.EndsWith(" " + name, StringComparison.Ordinal))
                {
                    title = title.Substring(0, title.Length - name.Length - 1);
                }
            }

            if (!string.IsNullOrWhiteSpace(expected) && WithoutArticle(title) == WithoutArticle(expected))
            {
                return Decision.Accept();
            }

            // Separator noise ("FranzKafka The Castle", "Franz Kafka  The Castle") defeats the
            // space-delimited strip above; compare again ignoring separators entirely.
            if (!string.IsNullOrWhiteSpace(expected) && SeparatorsRemoved(title) == SeparatorsRemoved(expected))
            {
                return Decision.Accept();
            }

            foreach (var name in new[] { author, reversedAuthor }.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
            {
                if (SeparatorsRemoved(title) == SeparatorsRemoved(name) + SeparatorsRemoved(expected))
                {
                    return Decision.Accept();
                }
            }

            return Decision.Reject("Soulseek release title cannot be confidently matched to the requested book; series labels alone are not a title match");
        }

        private static string WithoutArticle(string value) => Regex.Replace(value, @"^(?:the|an|a)\s+", string.Empty);

        private static string SeparatorsRemoved(string value) => value.Replace(" ", string.Empty);

        private static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            // Exclude series/volume descriptors, narrator braces and format tags before comparison.
            value = Regex.Replace(value, @"\[[^\]]*\]|\([^)]*\)|\{[^}]*\}", " ");
            value = AudiobookMarkerRegex.Replace(value, " ");
            value = new string(value.Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
            return Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+", " ").Trim();
        }
    }
}
