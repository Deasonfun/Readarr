using System;
using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Configuration
{
    [TestFixture]
    [NonParallelizable]
    public class MetadataSourceEnvironmentFixture : TestBase<ConfigService>
    {
        private string _original;

        [SetUp]
        public void Setup()
        {
            _original = Environment.GetEnvironmentVariable("READARR_METADATA_SOURCE");
            Environment.SetEnvironmentVariable("READARR_METADATA_SOURCE", null);
            Mocker.GetMock<IConfigRepository>().Setup(r => r.All()).Returns(new List<Config>());
        }

        [TearDown]
        public void RestoreEnvironment()
        {
            Environment.SetEnvironmentVariable("READARR_METADATA_SOURCE", _original);
        }

        [Test]
        public void absent_environment_preserves_existing_default()
        {
            Subject.MetadataSource.Should().BeEmpty();
        }

        [Test]
        public void environment_supplies_companion_url_for_fresh_config()
        {
            Environment.SetEnvironmentVariable("READARR_METADATA_SOURCE", "http://metadata:8788");
            Subject.MetadataSource.Should().Be("http://metadata:8788");
        }

        [Test]
        public void saved_metadata_source_takes_precedence_over_environment()
        {
            Environment.SetEnvironmentVariable("READARR_METADATA_SOURCE", "http://metadata:8788");
            Mocker.GetMock<IConfigRepository>().Setup(r => r.All()).Returns(new List<Config>
            {
                new Config { Key = "metadatasource", Value = "https://existing.example" }
            });
            Subject.MetadataSource.Should().Be("https://existing.example");
        }
    }
}
