using System.Linq;
using System.Reflection;
using NUnit.Framework;
using NzbDrone.Common.Reflection;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Indexers.Slskd;

namespace NzbDrone.Core.Test.IndexerTests.SlskdTests
{
    [TestFixture]
    public class SlskdIndexerSettingsFixture
    {
        private SlskdIndexerSettings ValidSettings() => new SlskdIndexerSettings { ApiKey = "secret" };

        [Test]
        public void provider_settings_contracts_must_have_unique_names_for_api_resolution()
        {
            var assembly = typeof(SlskdIndexerSettings).Assembly;
            Assert.That(assembly.FindTypeByName(nameof(SlskdIndexerSettings)), Is.EqualTo(typeof(SlskdIndexerSettings)));
            Assert.That(assembly.FindTypeByName("SlskdSettings"), Is.EqualTo(typeof(NzbDrone.Core.Download.Clients.Slskd.SlskdSettings)));
        }

        [Test]
        public void should_default_to_both_media_types_and_bounded_search()
        {
            var settings = ValidSettings();
            Assert.That(settings.Validate().IsValid, Is.True);
            Assert.That(settings.MediaType, Is.EqualTo(SlskdMediaType.Both));
            Assert.That(settings.SearchTimeout, Is.EqualTo(30));
            Assert.That(settings.ResultLimit, Is.Null);
            Assert.That(settings.EarlyReleaseLimit, Is.Null);
        }

        [TestCase("http://localhost:5030")]
        [TestCase("https://slskd.example/prefix")]
        public void should_allow_http_urls_and_proxy_path_prefixes(string url)
        {
            var settings = ValidSettings();
            settings.BaseUrl = url;
            Assert.That(settings.Validate().IsValid, Is.True);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("localhost:5030")]
        [TestCase("file:///etc/passwd")]
        [TestCase("ftp://slskd.example")]
        [TestCase("https://user:password@slskd.example")]
        [TestCase("https://slskd.example?apiKey=secret")]
        [TestCase("https://slskd.example#fragment")]
        public void should_reject_invalid_urls_or_embedded_credentials(string url)
        {
            var settings = ValidSettings();
            settings.BaseUrl = url;
            Assert.That(settings.Validate().IsValid, Is.False);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" ")]
        public void should_require_api_key(string apiKey)
        {
            var settings = ValidSettings();
            settings.ApiKey = apiKey;
            Assert.That(settings.Validate().IsValid, Is.False);
        }

        [TestCase(4, false)]
        [TestCase(5, true)]
        [TestCase(120, true)]
        [TestCase(121, false)]
        public void should_bound_timeout(int timeout, bool valid)
        {
            var settings = ValidSettings();
            settings.SearchTimeout = timeout;
            Assert.That(settings.Validate().IsValid, Is.EqualTo(valid));
        }

        [TestCase(null, true)]
        [TestCase(0, false)]
        [TestCase(1, true)]
        [TestCase(1000, true)]
        [TestCase(1001, false)]
        public void should_validate_optional_result_limit(int? limit, bool valid)
        {
            var settings = ValidSettings();
            settings.ResultLimit = limit;
            Assert.That(settings.Validate().IsValid, Is.EqualTo(valid));
        }

        [Test]
        public void should_reject_unknown_media_type()
        {
            var settings = ValidSettings();
            settings.MediaType = (SlskdMediaType)42;
            Assert.That(settings.Validate().IsValid, Is.False);
        }

        [Test]
        public void should_expose_gui_schema_with_secret_api_key_and_media_selector()
        {
            var fields = typeof(SlskdIndexerSettings).GetProperties()
                .Where(p => p.GetCustomAttribute<FieldDefinitionAttribute>() != null)
                .ToDictionary(p => p.Name, p => p.GetCustomAttribute<FieldDefinitionAttribute>());
            Assert.That(fields.Keys, Is.EquivalentTo(new[] { "BaseUrl", "ApiKey", "MediaType", "SearchTimeout", "ResultLimit", "EarlyReleaseLimit" }));
            Assert.That(fields["ApiKey"].Privacy, Is.EqualTo(PrivacyLevel.ApiKey));
            Assert.That(fields["ApiKey"].Type, Is.EqualTo(FieldType.Password));
            Assert.That(fields["BaseUrl"].Type, Is.EqualTo(FieldType.Url));
            Assert.That(fields["MediaType"].Type, Is.EqualTo(FieldType.Select));
            Assert.That(fields["MediaType"].SelectOptions, Is.EqualTo(typeof(SlskdMediaType)));
            Assert.That(fields["SearchTimeout"].Type, Is.EqualTo(FieldType.Number));
            Assert.That(fields["ResultLimit"].Type, Is.EqualTo(FieldType.Number));
            Assert.That(fields.Values.Select(f => f.Order).Distinct().Count(), Is.EqualTo(fields.Count));
        }
    }
}
