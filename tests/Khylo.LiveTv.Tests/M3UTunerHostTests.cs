using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Khylo.Common.Net;
using Khylo.Controller;
using Khylo.Controller.Configuration;
using Khylo.Controller.Library;
using Khylo.Controller.LiveTv;
using Khylo.Controller.MediaEncoding;
using Khylo.LiveTv.TunerHosts;
using Khylo.Model.Dto;
using Khylo.Model.IO;
using Khylo.Model.LiveTv;
using Khylo.Model.MediaInfo;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Khylo.LiveTv.Tests
{
    public class M3UTunerHostTests
    {
        [Theory]
        [InlineData("http://example.com/live/1234.m3u8", 0)]
        [InlineData("http://example.com/live/1234.ts", 0)]
        [InlineData("http://example.com/live/1234", 2)]
        public async Task GetChannelStreamMediaSources_AppsNeverConnectToTheProviderThemselves(string path, int tunerCount)
        {
            var mediaSourceManager = new Mock<IMediaSourceManager>();
            mediaSourceManager.Setup(x => x.GetPathProtocol(It.IsAny<string>())).Returns(MediaProtocol.Http);

            var host = new TestableM3UTunerHost(
                Mock.Of<IServerConfigurationManager>(),
                mediaSourceManager.Object,
                Mock.Of<ILogger<M3UTunerHost>>(),
                Mock.Of<IFileSystem>(),
                Mock.Of<IHttpClientFactory>(),
                Mock.Of<IServerApplicationHost>(),
                Mock.Of<INetworkManager>(),
                Mock.Of<IStreamHelper>(),
                Mock.Of<IMediaEncoder>());

            var sources = await host.GetMediaSources(
                new TunerHostInfo { TunerCount = tunerCount, EnableStreamLooping = false },
                new ChannelInfo { Path = path });

            Assert.False(sources[0].SupportsDirectPlay);
        }

        private sealed class TestableM3UTunerHost : M3UTunerHost
        {
            public TestableM3UTunerHost(
                IServerConfigurationManager config,
                IMediaSourceManager mediaSourceManager,
                ILogger<M3UTunerHost> logger,
                IFileSystem fileSystem,
                IHttpClientFactory httpClientFactory,
                IServerApplicationHost appHost,
                INetworkManager networkManager,
                IStreamHelper streamHelper,
                IMediaEncoder mediaEncoder)
                : base(config, mediaSourceManager, logger, fileSystem, httpClientFactory, appHost, networkManager, streamHelper, mediaEncoder)
            {
            }

            public Task<List<MediaSourceInfo>> GetMediaSources(TunerHostInfo tuner, ChannelInfo channel)
                => GetChannelStreamMediaSources(tuner, channel, CancellationToken.None);
        }
    }
}
