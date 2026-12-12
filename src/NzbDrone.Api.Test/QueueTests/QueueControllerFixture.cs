using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Books;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Pending;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.ImportLists;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Queue;
using NzbDrone.Core.RootFolders;
using NzbDrone.SignalR;
using NzbDrone.Test.Common;
using Readarr.Api.V1.Queue;
using Readarr.Http;

namespace NzbDrone.Api.Test.QueueTests
{
    [TestFixture]
    public class QueueControllerFixture : TestBase
    {
        private QueueController _controller;
        private List<Queue> _queue;

        [SetUp]
        public void Setup()
        {
            // QualityProfileService is constructed by the controller's consumer;
            // GetDefaultProfile only needs the format list.
            Mocker.GetMock<ICustomFormatService>()
                .Setup(s => s.All())
                .Returns(new List<CustomFormat>());

            Mocker.GetMock<IQueueService>()
                .Setup(s => s.GetQueue())
                .Returns(() => _queue ?? new List<Queue>());

            Mocker.GetMock<IPendingReleaseService>()
                .Setup(s => s.GetPendingQueue())
                .Returns(new List<Queue>());

            var qualityProfileService = new QualityProfileService(
                Mocker.GetMock<IProfileRepository>().Object,
                Mocker.GetMock<IAuthorService>().Object,
                Mocker.GetMock<IImportListFactory>().Object,
                Mocker.GetMock<ICustomFormatService>().Object,
                Mocker.GetMock<IRootFolderService>().Object,
                TestLogger);

            _controller = new QueueController(
                Mocker.GetMock<IBroadcastSignalRMessage>().Object,
                Mocker.GetMock<IQueueService>().Object,
                Mocker.GetMock<IPendingReleaseService>().Object,
                qualityProfileService,
                Mocker.GetMock<ITrackedDownloadService>().Object,
                Mocker.GetMock<IFailedDownloadService>().Object,
                Mocker.GetMock<IIgnoredDownloadService>().Object,
                Mocker.GetMock<IProvideDownloadClient>().Object,
                Mocker.GetMock<IBlocklistService>().Object);
        }

        private Queue GivenQueueItem(string title, Author author)
        {
            return new Queue
            {
                Id = 1,
                Title = title,
                Author = author,
                Status = "Downloading",
                Size = 100,
                Sizeleft = 50,
                Timeleft = TimeSpan.FromMinutes(10),
                Quality = new QualityModel(Quality.M4B),
                Protocol = DownloadProtocol.Soulseek,
                DownloadClient = "slskd-local",
                DownloadId = title
            };
        }

        [Test]
        public void should_include_unknown_author_items_when_include_unknown_author_items_is_true()
        {
            // An slskd item whose author could not be resolved, alongside one
            // that resolved normally. Both must be surfaced on request.
            _queue = new List<Queue>
            {
                GivenQueueItem("The Castle [M4B]", null),
                GivenQueueItem("Franz Kafka - The Castle [FLAC]", new Author { Id = 5, Name = "Franz Kafka" })
            };

            var result = _controller.GetQueue(new PagingRequestResource { Page = 1, PageSize = 10 }, includeUnknownAuthorItems: true);

            result.Records.Should().HaveCount(2);
            result.TotalRecords.Should().Be(2);
        }

        [Test]
        public void should_filter_out_unknown_author_items_by_default()
        {
            // The API default keeps unattributed items out of the queue; callers
            // that pass includeUnknownAuthorItems explicitly keep working.
            _queue = new List<Queue>
            {
                GivenQueueItem("The Castle [M4B]", null),
                GivenQueueItem("Franz Kafka - The Castle [FLAC]", new Author { Id = 5, Name = "Franz Kafka" })
            };

            var result = _controller.GetQueue(new PagingRequestResource { Page = 1, PageSize = 10 });

            result.Records.Should().HaveCount(1);
            result.Records.First().AuthorId.Should().Be(5);
            result.TotalRecords.Should().Be(1);
        }
    }
}
