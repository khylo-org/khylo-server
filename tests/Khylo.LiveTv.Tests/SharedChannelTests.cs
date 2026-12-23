using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Khylo.Common.Configuration;
using Khylo.Controller;
using Khylo.LiveTv.Sharing;
using Khylo.Model.Configuration;
using Khylo.Model.Dto;
using Khylo.Model.LiveTv;
using Khylo.Model.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Khylo.LiveTv.Tests;

public sealed class SharedChannelTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("khylo-live").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task EightViewersOnOneChannel_UseOneConnection()
    {
        using var provider = new Provider();
        using var channel = Open(provider);
        await channel.Open(Token);
        var viewers = Enumerable.Range(0, 8).Select(_ => channel.GetStream()).ToList();

        var seen = await Task.WhenAll(viewers.Select(v => ReadPacketsAsync(v, 400)));

        Assert.Equal(1, provider.Connections);
        Assert.Equal(8, channel.Readers);
        Assert.All(seen, AssertInOrder);
        viewers.ForEach(v => v.Dispose());
    }

    [Fact]
    public async Task ProviderDrops_ViewersCarryOn()
    {
        using var provider = new Provider { PacketsPerConnection = 150, ExtraBytesAtEnd = 77 };
        using var channel = Open(provider);
        await channel.Open(Token);
        await using var viewer = channel.GetStream();

        // Every connection ends with half a packet; all that comes through must still be whole packets
        await ReadPacketsAsync(viewer, 500);

        Assert.True(provider.Connections >= 3);
        Assert.Equal(1, provider.MostAtOnce);
    }

    [Fact]
    public async Task LastViewerLeaves_ConnectionIsFreeAtOnce()
    {
        using var provider = new Provider();
        using var channel = Open(provider);
        await channel.Open(Token);
        var ended = false;
        channel.Ended += (_, _) => ended = true;
        var viewer = channel.GetStream();
        await ReadPacketsAsync(viewer, 20);

        channel.CloseWhenUnused();
        Assert.True(channel.IsRunning);
        await viewer.DisposeAsync();

        await WaitForAsync(() => !channel.IsRunning && provider.Open == 0, 3);
        Assert.True(ended);
    }

    [Fact]
    public async Task GoodbyeSaidTwice_DoesNotCutOffTheOthers()
    {
        using var provider = new Provider();
        using var channel = Open(provider);
        await channel.Open(Token);
        await using var stays = channel.GetStream();

        channel.CloseWhenUnused();
        await Task.Delay(TimeSpan.FromSeconds(11), Token);

        Assert.True(channel.IsRunning);
        Assert.Equal(1, channel.ConsumerCount);
        await ReadPacketsAsync(stays, 100);
    }

    [Fact]
    public async Task ChannelThatDoesNotAnswer_FailsAndFreesTheConnection()
    {
        using var provider = new Provider { Status = HttpStatusCode.Forbidden };
        using var channel = Open(provider);
        await Assert.ThrowsAsync<HttpRequestException>(() => channel.Open(Token));
        Assert.False(channel.IsRunning);
    }

    [Fact]
    public async Task Buffer_KeepsItsSize_AndAPausedViewerGoesOnFromTheOldestPart()
    {
        const int Part = ChannelBuffer.PacketSize * 100;
        using var buffer = new ChannelBuffer(Path.Combine(_folder, "b"), Part * 3, Part);
        await using var paused = buffer.OpenReader(TimeSpan.Zero);
        for (var i = 0; i < 2000; i++)
        {
            buffer.Write(Provider.Packet(i));
        }

        Assert.True(Directory.GetFiles(_folder, "b.*").Length <= 4);
        var seen = await ReadPacketsAsync(paused, 250);
        Assert.Equal(1700, seen[0]);
        AssertInOrder(seen);

        buffer.Finish();
        await ReadPacketsAsync(paused, 50);
        Assert.Equal(0, await paused.ReadAsync(new byte[10], Token));
    }

    [Fact]
    public void BestQuality_IsChosen()
    {
        const string List = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360\nlow.m3u8\n#EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=1,BANDWIDTH=6000000\n/hd/high.m3u8?x=1\n";
        Assert.Equal("http://tv.example/hd/high.m3u8?x=1", HlsPlaylist.FindBest(List, new Uri("http://tv.example/a/b.m3u8"))?.AbsoluteUri);
        Assert.Null(HlsPlaylist.FindBest("#EXTM3U\n#EXTINF:6,\na.ts\n", new Uri("http://tv.example/")));
        Assert.Null(HlsPlaylist.FindBest(List + "#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a\",URI=\"a.m3u8\"\n", new Uri("http://tv.example/")));
    }

    [Fact]
    public void NonWebVariant_IsRejected()
    {
        // The chosen variant is handed to ffmpeg, which can open file:, gopher:, concat: and more, so a
        // higher-bandwidth non-web variant must be skipped in favour of a plain web one.
        const string Mixed = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000\nhttp://tv.example/low.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=9000000\ngopher://tv.example/evil\n";
        Assert.Equal("http://tv.example/low.m3u8", HlsPlaylist.FindBest(Mixed, new Uri("http://tv.example/a/b.m3u8"))?.AbsoluteUri);

        // When every variant points somewhere other than the web, nothing is chosen and the caller
        // falls back to the channel's own (already validated) address.
        const string AllBad = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=9000000\nfile:///etc/passwd\n";
        Assert.Null(HlsPlaylist.FindBest(AllBad, new Uri("http://tv.example/a/b.m3u8")));
    }

    private static void AssertInOrder(List<int> seen)
        => Assert.Equal(Enumerable.Range(seen[0], seen.Count), seen);

    private static async Task<List<int>> ReadPacketsAsync(Stream stream, int count)
    {
        var packet = new byte[ChannelBuffer.PacketSize];
        var seen = new List<int>();
        for (var i = 0; i < count; i++)
        {
            await stream.ReadExactlyAsync(packet, Token);
            Assert.Equal(0x47, packet[0]);
            Assert.All(packet[5..], b => Assert.Equal(1, b));
            seen.Add(BitConverter.ToInt32(packet, 1));
        }

        return seen;
    }

    private static async Task WaitForAsync(Func<bool> done, int seconds)
    {
        for (var i = 0; i < seconds * 20 && !done(); i++)
        {
            await Task.Delay(50, Token);
        }

        Assert.True(done());
    }

    private SharedChannelStream Open(Provider provider)
    {
        var config = new Mock<IConfigurationManager>();
        config.Setup(c => c.GetConfiguration("encoding")).Returns(new EncodingOptions { TranscodingTempPath = _folder });
        var paths = new Mock<IApplicationPaths>();
        paths.SetupGet(p => p.CachePath).Returns(_folder);
        config.SetupGet(c => c.CommonApplicationPaths).Returns(paths.Object);
        var clients = new Mock<IHttpClientFactory>();
        clients.Setup(c => c.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(provider, false));
        return new SharedChannelStream(
            new MediaSourceInfo { Path = "http://provider.example/live/1", Protocol = MediaProtocol.Http, RequiredHttpHeaders = [] },
            new TunerHostInfo { Id = "tuner" },
            "channel",
            null,
            clients.Object,
            Mock.Of<IServerApplicationHost>(),
            config.Object,
            NullLogger.Instance);
    }

    /// <summary>Stands in for an IPTV provider, and counts how many connections it has.</summary>
    private sealed class Provider : HttpMessageHandler
    {
        private int _connections;
        private int _open;
        private int _next;

        public int PacketsPerConnection { get; init; } = int.MaxValue;

        public int ExtraBytesAtEnd { get; init; }

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public int Connections => _connections;

        public int Open => _open;

        public int MostAtOnce { get; private set; }

        public static byte[] Packet(int number)
        {
            var packet = new byte[ChannelBuffer.PacketSize];
            Array.Fill(packet, (byte)1);
            packet[0] = 0x47;
            BitConverter.TryWriteBytes(packet.AsSpan(1), number);
            return packet;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _connections);
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _open));
            return Task.FromResult(new HttpResponseMessage(Status) { RequestMessage = request, Content = new StreamContent(new Feed(this)) });
        }

        private sealed class Feed(Provider provider) : Stream
        {
            private byte[] _waiting = [];
            private int _sent;
            private bool _isClosed;

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => 0; set => throw new NotSupportedException(); }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_waiting.Length == 0)
                {
                    if (_sent > provider.PacketsPerConnection)
                    {
                        return 0;
                    }

                    if (_sent % 20 == 0)
                    {
                        await Task.Delay(10, cancellationToken);
                    }

                    _waiting = _sent++ < provider.PacketsPerConnection ? Packet(provider._next++) : Packet(0)[..provider.ExtraBytesAtEnd];
                }

                // Never in step with the packets, like a real connection
                var now = Math.Min(Math.Min(buffer.Length, _waiting.Length), 131);
                _waiting.AsMemory(0, now).CopyTo(buffer);
                _waiting = _waiting[now..];
                return now;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
                => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (!_isClosed)
                {
                    _isClosed = true;
                    Interlocked.Decrement(ref provider._open);
                }

                base.Dispose(disposing);
            }
        }
    }
}
