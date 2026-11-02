using Newtonsoft.Json;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.RootFolders;

namespace NzbDrone.Core.Test.RootFolderTests
{
    [TestFixture]
    public class MonitoringDefaultsFixture
    {
        [Test]
        public void new_root_folder_defaults_to_no_monitoring()
        {
            var root = new RootFolder();
            Assert.That(root.DefaultMonitorOption, Is.EqualTo(MonitorTypes.None));
            Assert.That(root.DefaultNewItemMonitorOption, Is.EqualTo(NewItemMonitorTypes.None));
        }

        [Test]
        public void omitted_json_options_default_to_no_monitoring()
        {
            var root = JsonConvert.DeserializeObject<RootFolder>("{}");
            var author = JsonConvert.DeserializeObject<Author>("{}");
            var options = JsonConvert.DeserializeObject<MonitoringOptions>("{}");
            Assert.That(root.DefaultMonitorOption, Is.EqualTo(MonitorTypes.None));
            Assert.That(root.DefaultNewItemMonitorOption, Is.EqualTo(NewItemMonitorTypes.None));
            Assert.That(author.MonitorNewItems, Is.EqualTo(NewItemMonitorTypes.None));
            Assert.That(options.Monitor, Is.EqualTo(MonitorTypes.None));
        }

        [Test]
        public void explicit_existing_all_choices_are_preserved()
        {
            var root = JsonConvert.DeserializeObject<RootFolder>("{\"defaultMonitorOption\":\"all\",\"defaultNewItemMonitorOption\":\"all\"}");
            var author = JsonConvert.DeserializeObject<Author>("{\"monitorNewItems\":\"all\"}");
            var options = JsonConvert.DeserializeObject<MonitoringOptions>("{\"monitor\":\"all\"}");
            Assert.That(root.DefaultMonitorOption, Is.EqualTo(MonitorTypes.All));
            Assert.That(root.DefaultNewItemMonitorOption, Is.EqualTo(NewItemMonitorTypes.All));
            Assert.That(author.MonitorNewItems, Is.EqualTo(NewItemMonitorTypes.All));
            Assert.That(options.Monitor, Is.EqualTo(MonitorTypes.All));
        }
    }
}
