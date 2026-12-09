#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Khylo.Common.Extensions;
using Khylo.Common.Net;
using Khylo.Controller;
using Khylo.Controller.Configuration;
using Khylo.Controller.Library;
using Khylo.Controller.LiveTv;
using Khylo.Controller.MediaEncoding;
using Khylo.Extensions;
using Khylo.LiveTv.Sharing;
using Khylo.Model.Dto;
using Khylo.Model.Entities;
using Khylo.Model.IO;
using Khylo.Model.LiveTv;
using Khylo.Model.MediaInfo;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Khylo.LiveTv.TunerHosts
{
    public class M3UTunerHost : BaseTunerHost, ITunerHost, IConfigurableTunerHost, IPlaylistTunerHost
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IServerApplicationHost _appHost;
        private readonly INetworkManager _networkManager;
        private readonly IMediaSourceManager _mediaSourceManager;
        private readonly IStreamHelper _streamHelper;
        private readonly IMediaEncoder _mediaEncoder;

        public M3UTunerHost(
            IServerConfigurationManager config,
            IMediaSourceManager mediaSourceManager,
            ILogger<M3UTunerHost> logger,
            IFileSystem fileSystem,
            IHttpClientFactory httpClientFactory,
            IServerApplicationHost appHost,
            INetworkManager networkManager,
            IStreamHelper streamHelper,
            IMediaEncoder mediaEncoder)
            : base(config, logger, fileSystem)
        {
            _httpClientFactory = httpClientFactory;
            _appHost = appHost;
            _networkManager = networkManager;
            _mediaSourceManager = mediaSourceManager;
            _streamHelper = streamHelper;
            _mediaEncoder = mediaEncoder;
        }

        public override string Type => "m3u";

        public virtual string Name => "M3U Tuner";

        private string GetFullChannelIdPrefix(TunerHostInfo info)
        {
            return ChannelIdPrefix + info.Url.GetMD5().ToString("N", CultureInfo.InvariantCulture);
        }

        protected override async Task<List<ChannelInfo>> GetChannelsInternal(TunerHostInfo tuner, CancellationToken cancellationToken)
        {
            var channels = await GetAllPlaylistChannels(tuner, cancellationToken).ConfigureAwait(false);

            // Only the channels picked for Live TV are imported; big IPTV playlists hold tens of thousands
            if (tuner.EnableChannelSelection)
            {
                var total = channels.Count;
                channels = channels.Where(c => PlaylistChannelSelector.IsIncluded(tuner, c)).ToList();
                Logger.LogInformation("Importing {Count} of {Total} playlist channels from {Tuner}", channels.Count, total, tuner.FriendlyName ?? tuner.Id);
            }

            return channels;
        }

        /// <inheritdoc />
        public async Task<List<ChannelInfo>> GetAllPlaylistChannels(TunerHostInfo tuner, CancellationToken cancellationToken)
        {
            var channelIdPrefix = GetFullChannelIdPrefix(tuner);

            return await new M3uParser(Logger, _httpClientFactory)
                .Parse(tuner, channelIdPrefix, cancellationToken)
                .ConfigureAwait(false);
        }

        protected override async Task<ILiveStream> GetChannelStream(TunerHostInfo tunerHost, ChannelInfo channel, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
        {
            // Only other channels count: everyone on the same channel shares one connection
            var inUse = currentLiveStreams.Count(i => string.Equals(i.TunerHostId, tunerHost.Id, StringComparison.OrdinalIgnoreCase) && i is not ISharedLiveStream { IsRunning: false });
            if (tunerHost.TunerCount > 0 && inUse >= tunerHost.TunerCount)
            {
                throw new LiveTvLimitException("All of the provider's connections are in use for other channels.");
            }

            var sources = await GetChannelStreamMediaSources(tunerHost, channel, cancellationToken).ConfigureAwait(false);
            var mediaSource = sources[0];

            // Every channel is fetched once and passed on, whatever kind it is
            if (mediaSource.Protocol is MediaProtocol.Http or MediaProtocol.Rtsp or MediaProtocol.Rtp or MediaProtocol.Udp)
            {
                return new SharedChannelStream(mediaSource, tunerHost, streamId, _mediaEncoder.EncoderPath, _httpClientFactory, _appHost, Config, Logger);
            }

            return new LiveStream(mediaSource, tunerHost, FileSystem, Logger, Config, _streamHelper);
        }

        public async Task Validate(TunerHostInfo info)
        {
            using (await new M3uParser(Logger, _httpClientFactory).GetListingsStream(info, CancellationToken.None).ConfigureAwait(false))
            {
            }
        }

        protected override Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(TunerHostInfo tuner, ChannelInfo channel, CancellationToken cancellationToken)
        {
            return Task.FromResult(new List<MediaSourceInfo> { CreateMediaSourceInfo(tuner, channel) });
        }

        protected virtual MediaSourceInfo CreateMediaSourceInfo(TunerHostInfo info, ChannelInfo channel)
        {
            var path = channel.Path;

            // Never straight from the provider: an app doing that would use a connection of its own
            const bool SupportsDirectPlay = false;
            var supportsDirectStream = !info.EnableStreamLooping;

            var protocol = _mediaSourceManager.GetPathProtocol(path);

            var isRemote = true;
            Uri.TryCreate(path, UriKind.Absolute, out var uri);
            if (uri is not null)
            {
                isRemote = !_networkManager.IsInLocalNetwork(uri.Host);
            }

            var httpHeaders = new Dictionary<string, string>();

            if (protocol == MediaProtocol.Http)
            {
                // Use user-defined user-agent. If there isn't one, make it look like a browser.
                httpHeaders[HeaderNames.UserAgent] = string.IsNullOrWhiteSpace(info.UserAgent) ?
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36" :
                    info.UserAgent;
            }

            var mediaSource = new MediaSourceInfo
            {
                Path = path,
                Protocol = protocol,
                MediaStreams = new MediaStream[]
                {
                    new MediaStream
                    {
                        Type = MediaStreamType.Video,
                        // Set the index to -1 because we don't know the exact index of the video stream within the container
                        Index = -1,
                        IsInterlaced = true
                    },
                    new MediaStream
                    {
                        Type = MediaStreamType.Audio,
                        // Set the index to -1 because we don't know the exact index of the audio stream within the container
                        Index = -1
                    }
                },
                RequiresOpening = true,
                RequiresClosing = true,
                RequiresLooping = info.EnableStreamLooping,

                ReadAtNativeFramerate = info.ReadAtNativeFramerate,

                Id = channel.Path.GetMD5().ToString("N", CultureInfo.InvariantCulture),
                IsInfiniteStream = true,
                IsRemote = isRemote,

                IgnoreDts = info.IgnoreDts,
                SupportsDirectPlay = SupportsDirectPlay,
                SupportsDirectStream = supportsDirectStream,

                RequiredHttpHeaders = httpHeaders,
                UseMostCompatibleTranscodingProfile = !info.AllowFmp4TranscodingContainer,
                FallbackMaxStreamingBitrate = info.FallbackMaxStreamingBitrate
            };

            mediaSource.InferTotalBitrate();

            return mediaSource;
        }

        public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
        {
            return Task.FromResult(new List<TunerHostInfo>());
        }
    }
}
