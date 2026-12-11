using System;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.MetadataSource.Hardcover;

namespace NzbDrone.Core.Test.MetadataSource.Hardcover
{
    [TestFixture]
    public class HardcoverTokenResolverFixture
    {
        private const string StoredToken = "stored-hardcover-token";
        private const string EnvToken = "env-hardcover-token";

        private Mock<IConfigService> _config;
        private string _previousApiKey;

        [SetUp]
        public void Setup()
        {
            _previousApiKey = Environment.GetEnvironmentVariable(HardcoverTokenResolver.EnvironmentVariable);
            Environment.SetEnvironmentVariable(HardcoverTokenResolver.EnvironmentVariable, null);

            _config = new Mock<IConfigService>();
            _config.Setup(c => c.HardcoverApiToken).Returns(string.Empty);
        }

        [TearDown]
        public void TearDown()
        {
            Environment.SetEnvironmentVariable(HardcoverTokenResolver.EnvironmentVariable, _previousApiKey);
        }

        [Test]
        public void resolve_token_returns_empty_when_nothing_is_configured()
        {
            Assert.That(HardcoverTokenResolver.ResolveToken(_config.Object), Is.Empty);
            Assert.That(HardcoverTokenResolver.TokenFromEnvironment, Is.False);
        }

        [Test]
        public void resolve_token_returns_the_stored_value_when_no_environment_variable_is_set()
        {
            _config.Setup(c => c.HardcoverApiToken).Returns(StoredToken);

            Assert.That(HardcoverTokenResolver.ResolveToken(_config.Object), Is.EqualTo(StoredToken));
        }

        [Test]
        public void resolve_token_prefers_the_environment_variable_over_the_stored_value()
        {
            _config.Setup(c => c.HardcoverApiToken).Returns(StoredToken);
            Environment.SetEnvironmentVariable(HardcoverTokenResolver.EnvironmentVariable, EnvToken);

            Assert.That(HardcoverTokenResolver.ResolveToken(_config.Object), Is.EqualTo(EnvToken));
            Assert.That(HardcoverTokenResolver.TokenFromEnvironment, Is.True);
        }

        [Test]
        public void resolve_token_ignores_a_blank_environment_variable()
        {
            _config.Setup(c => c.HardcoverApiToken).Returns(StoredToken);
            Environment.SetEnvironmentVariable(HardcoverTokenResolver.EnvironmentVariable, "   ");

            Assert.That(HardcoverTokenResolver.ResolveToken(_config.Object), Is.EqualTo(StoredToken));
            Assert.That(HardcoverTokenResolver.TokenFromEnvironment, Is.False);
        }

        [Test]
        public void mask_token_hides_a_configured_secret_and_leaves_an_unset_one_empty()
        {
            Assert.That(HardcoverTokenResolver.MaskToken(string.Empty), Is.Empty);
            Assert.That(HardcoverTokenResolver.MaskToken(null), Is.Empty);
            Assert.That(HardcoverTokenResolver.MaskToken(StoredToken), Is.EqualTo(HardcoverTokenResolver.Mask));
            Assert.That(HardcoverTokenResolver.MaskToken(StoredToken), Does.Not.Contain(StoredToken));
        }

        [Test]
        public void posted_mask_keeps_the_stored_token()
        {
            Assert.That(HardcoverTokenResolver.NormalizeSubmittedToken(HardcoverTokenResolver.Mask, StoredToken), Is.EqualTo(StoredToken));
        }

        [Test]
        public void omitted_field_keeps_the_stored_token()
        {
            Assert.That(HardcoverTokenResolver.NormalizeSubmittedToken(null, StoredToken), Is.EqualTo(StoredToken));
        }

        [Test]
        public void empty_posted_value_clears_the_stored_token()
        {
            Assert.That(HardcoverTokenResolver.NormalizeSubmittedToken(string.Empty, StoredToken), Is.Empty);
        }

        [Test]
        public void new_posted_value_replaces_the_stored_token_trimmed()
        {
            Assert.That(HardcoverTokenResolver.NormalizeSubmittedToken("  brand-new-token  ", StoredToken), Is.EqualTo("brand-new-token"));
        }

        [Test]
        public void mask_detection_is_exact()
        {
            Assert.That(HardcoverTokenResolver.IsMask(HardcoverTokenResolver.Mask), Is.True);
            Assert.That(HardcoverTokenResolver.IsMask(HardcoverTokenResolver.Mask + "x"), Is.False);
            Assert.That(HardcoverTokenResolver.IsMask(StoredToken), Is.False);
        }
    }
}
