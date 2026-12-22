using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Khylo.Controller.LiveTv;
using Khylo.LiveTv.TunerHosts;
using Khylo.Model.LiveTv;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Khylo.LiveTv.Tests
{
    public class M3uParserTests
    {
        [Theory]
        // The provider's stream id, in the address or as the tvg-id, is not a channel number
        [InlineData("#EXTINF:-1,Madison WI WISC CBS 3", "http://host/live/user/pass/339245.ts", null)]
        [InlineData("#EXTINF:-1,CBS 3", "http://host/live/user/pass/12.ts", null)]
        [InlineData("#EXTINF:-1 tvg-id=\"339245\",CBS 3", "http://host/live/user/pass/339245.ts", null)]
        [InlineData("#EXTINF:-1 tvg-chno=\"339245\",CBS 3", "http://host/live/user/pass/339245.ts", null)]
        [InlineData("#EXTINF:-1 tvg-chno=\"0\",CBS 3", "http://host/1.ts", null)]
        [InlineData("#EXTINF:-1 tvg-chno=\"-1\",CBS 3", "http://host/1.ts", null)]
        // Real numbers
        [InlineData("#EXTINF:-1 tvg-chno=\"4.1\" tvg-id=\"339245\",CBS 3", "http://host/339245.ts", "4.1")]
        [InlineData("#EXTINF:-1 tvg-chno=\"339245\" tvg-id=\"1204\",CBS 3", "http://host/339245.ts", "1204")]
        [InlineData("#EXTINF:-1 tvg-id=\"wisc.us\" channel-id=\"7\",CBS 3", "http://host/339245.ts", "7")]
        [InlineData("#EXTINF:0,84. VOX Schweiz", "http://host/339245.ts", "84")]
        [InlineData("#EXTINF:0,84.0 - VOX Schweiz", "http://host/339245.ts", "84.0")]
        public async Task Parse_ChannelNumber_IsOnlyARealNumber(string extInf, string url, string? expected)
        {
            var path = Path.GetTempFileName();
            try
            {
                await File.WriteAllTextAsync(path, $"#EXTM3U\n{extInf}\n{url}\n", TestContext.Current.CancellationToken);
                var parser = new M3uParser(NullLogger.Instance, Mock.Of<IHttpClientFactory>());

                var channels = await parser.Parse(new TunerHostInfo { Url = path, Id = "tuner" }, "m3u_", CancellationToken.None);

                Assert.Equal(expected, Assert.Single(channels).Number);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void SortName_ChannelWithoutNumber_ComesAfterNumberedOnes()
        {
            var numbered = new LiveTvChannel { Number = "1204", Name = "Zebra" };
            var first = new LiveTvChannel { Name = "Alpha" };
            var second = new LiveTvChannel { Name = "Beta" };

            Assert.True(string.CompareOrdinal(numbered.SortName, first.SortName) < 0);
            Assert.True(string.CompareOrdinal(first.SortName, second.SortName) < 0);
        }
    }
}
