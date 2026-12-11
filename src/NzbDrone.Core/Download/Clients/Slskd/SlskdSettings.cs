using System;
using System.Linq;
using FluentValidation;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Soulseek;
using NzbDrone.Core.ThingiProvider;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Download.Clients.Slskd
{
    public class SlskdSettingsValidator : AbstractValidator<SlskdSettings>
    {
        public SlskdSettingsValidator()
        {
            RuleFor(s => s.BaseUrl).Must(ValidUrl).WithMessage("Enter an HTTP(S) slskd URL, including any URL base, without credentials or query parameters");
            RuleFor(s => s.ApiKey).NotEmpty();
            RuleFor(s => s.CompletedDownloadRoot).Must(SlskdPathSafety.ValidRoot).WithMessage("Enter the absolute completed downloads directory as seen by slskd (not its incomplete directory)");
        }

        private static bool ValidUrl(string value)
        {
            try
            {
                SlskdProxy.NormalizeBaseUrl(value);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    public class SlskdSettings : IProviderConfig, ISlskdSettings
    {
        [FieldDefinition(0, Label = "Base URL", Type = FieldType.Textbox, HelpText = "slskd HTTP URL including optional URL base")]
        public string BaseUrl { get; set; } = "http://localhost:5030";

        [FieldDefinition(1, Label = "API Key", Type = FieldType.Password, Privacy = PrivacyLevel.ApiKey, HelpText = "Administrator API key; read access to /options is required to verify safe batch destinations")]
        public string ApiKey { get; set; }

        [FieldDefinition(2, Label = "Completed Download Root", Type = FieldType.Textbox, HelpText = "slskd directories.downloads, as seen by slskd. Configure Remote Path Mappings for this URL's host if Readarr sees a different path. Each job uses its own readarr/UUID subdirectory.")]
        public string CompletedDownloadRoot { get; set; }

        public NzbDroneValidationResult Validate() => new NzbDroneValidationResult(new SlskdSettingsValidator().Validate(this));
    }

    public static class SlskdPathSafety
    {
        public static bool ValidRoot(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
            {
                return false;
            }

            if (value.Length >= 2 && char.IsLetter(value[0]) && value[1] == ':' &&
                (value.Length < 3 || (value[2] != '/' && value[2] != '\\')))
            {
                return false;
            }

            var path = new OsPath(value);
            return path.IsRooted && !value.Replace('\\', '/').Split('/').Any(p => p == "." || p == "..");
        }

        public static string Leaf(string filename)
        {
            if (string.IsNullOrWhiteSpace(filename) || filename.Any(char.IsControl) || filename.StartsWith("/") || filename.StartsWith("\\") || filename.Contains(':'))
            {
                throw new ArgumentException("Unsafe Soulseek filename");
            }

            var segments = filename.Replace('\\', '/').Split('/');
            if (segments.Any(p => string.IsNullOrWhiteSpace(p) || p == "." || p == ".." || p.EndsWith(" ") || p.EndsWith(".") || p.IndexOfAny(new[] { '<', '>', '"', '|', '?', '*' }) >= 0))
            {
                throw new ArgumentException("Unsafe Soulseek filename");
            }

            var leaf = segments.Last();
            var stem = leaf.Split('.')[0].ToUpperInvariant();
            if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem))
            {
                throw new ArgumentException("Unsafe Soulseek filename");
            }

            return leaf;
        }

        public static bool ValidDestination(string id, string destination) => Guid.TryParseExact(id, "D", out _) && destination == "readarr/" + id;
    }
}
