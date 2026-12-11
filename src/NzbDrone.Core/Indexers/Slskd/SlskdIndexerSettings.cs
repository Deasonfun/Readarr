using System;
using FluentValidation;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Soulseek;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Indexers.Slskd
{
    public enum SlskdMediaType
    {
        Both = 0,
        Ebook = 1,
        Audiobook = 2
    }

    public class SlskdIndexerSettingsValidator : AbstractValidator<SlskdIndexerSettings>
    {
        public SlskdIndexerSettingsValidator()
        {
            RuleFor(x => x.BaseUrl).Must(BeHttpUrl).WithMessage("A valid HTTP or HTTPS slskd URL without credentials, query or fragment is required.");
            RuleFor(x => x.ApiKey).NotEmpty();
            RuleFor(x => x.SearchTimeout).InclusiveBetween(5, 120);
            RuleFor(x => x.ResultLimit).InclusiveBetween(1, 1000).When(x => x.ResultLimit.HasValue);
            RuleFor(x => x.MediaType).IsInEnum();
            RuleFor(x => x.EarlyReleaseLimit).GreaterThanOrEqualTo(0).When(x => x.EarlyReleaseLimit.HasValue);
        }

        private static bool BeHttpUrl(string value)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                   !string.IsNullOrWhiteSpace(uri.Host) && string.IsNullOrEmpty(uri.UserInfo) &&
                   string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);
        }
    }

    public class SlskdIndexerSettings : IIndexerSettings, ISlskdSettings
    {
        private static readonly SlskdIndexerSettingsValidator Validator = new SlskdIndexerSettingsValidator();

        [FieldDefinition(0, Label = "slskd URL", Type = FieldType.Url, HelpText = "HTTP(S) URL of slskd, including any reverse proxy path prefix")]
        public string BaseUrl { get; set; } = "http://localhost:5030";

        [FieldDefinition(1, Label = "API Key", Type = FieldType.Password, Privacy = PrivacyLevel.ApiKey, HelpText = "slskd API key with search and user directory access")]
        public string ApiKey { get; set; }

        [FieldDefinition(2, Label = "Media Type", Type = FieldType.Select, SelectOptions = typeof(SlskdMediaType))]
        public SlskdMediaType MediaType { get; set; } = SlskdMediaType.Both;

        [FieldDefinition(3, Label = "Search Timeout", Type = FieldType.Number, Unit = "seconds", HelpText = "Total search and directory browsing budget (5–120 seconds)")]
        public int SearchTimeout { get; set; } = 30;

        [FieldDefinition(4, Label = "Result Limit", Type = FieldType.Number, HelpText = "Maximum releases returned (1–1000); empty uses 1000", Advanced = true)]
        public int? ResultLimit { get; set; }

        [FieldDefinition(5, Label = "Early Download Limit", Type = FieldType.Number, Unit = "days", HelpText = "Time before release date Readarr will download, empty is no limit", Advanced = true)]
        public int? EarlyReleaseLimit { get; set; }

        public NzbDroneValidationResult Validate()
        {
            return new NzbDroneValidationResult(Validator.Validate(this));
        }
    }
}
