using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Khylo.Common.Configuration;
using Khylo.Common.Net;
using Khylo.Controller;
using Khylo.Controller.Library;
using Khylo.Model.Dto;
using Khylo.Model.LiveTv;
using Khylo.Model.MediaInfo;
using Microsoft.Extensions.Logging;

#pragma warning disable CA1711 // It is a stream, like the other live streams here
#pragma warning disable CA2213 // The buffer and the stop signal are disposed when fetching has ended

namespace Khylo.LiveTv.Sharing;

/// <summary>
/// A live channel that is fetched once, however many people watch or record it. The provider sees one connection, from this
/// server. If that connection drops it is made again, while the viewers carry on from what is already here.
/// </summary>
public sealed class SharedChannelStream : ISharedLiveStream, IDirectStreamProvider
{
    private const long BufferBytes = 1536L * 1024 * 1024;

    // Long enough for a paused app to come back, and for an app that has opened the channel to start reading
    private static readonly TimeSpan _unusedTime = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan _goodbyeTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _silenceTime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan _refusalTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan _giveUpTime = TimeSpan.FromSeconds(60);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IServerApplicationHost _appHost;
    private readonly ILogger _logger;
    private readonly string? _ffmpegPath;
    private readonly string _address;
    private readonly Dictionary<string, string> _headers;
    private readonly bool _nativeSpeed;
    private readonly bool _isHttp;
    private readonly ChannelBuffer _buffer;
    private readonly PacketAligner _aligner = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _lastData;
    private long _goodbyeAt;
    private int _isRunning;
    private bool _isDisposed;

    /// <summary>Initializes a new instance of the <see cref="SharedChannelStream"/> class.</summary>
    /// <param name="mediaSource">The channel's media source.</param>
    /// <param name="tuner">The tuner it comes from.</param>
    /// <param name="originalStreamId">The stream id the apps ask for.</param>
    /// <param name="ffmpegPath">Where ffmpeg is, for channels that aren't plain MPEG-TS. Null when they always are.</param>
    /// <param name="httpClientFactory">Makes the connections.</param>
    /// <param name="appHost">The server.</param>
    /// <param name="config">The server's settings.</param>
    /// <param name="logger">The log.</param>
    public SharedChannelStream(
        MediaSourceInfo mediaSource,
        TunerHostInfo tuner,
        string? originalStreamId,
        string? ffmpegPath,
        IHttpClientFactory httpClientFactory,
        IServerApplicationHost appHost,
        IConfigurationManager config,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(mediaSource);
        ArgumentNullException.ThrowIfNull(tuner);
        MediaSource = mediaSource;
        TunerHostId = tuner.Id;
        OriginalStreamId = originalStreamId;
        ConsumerCount = 1;
        _address = mediaSource.Path;
        _isHttp = mediaSource.Protocol == MediaProtocol.Http;
        _headers = new Dictionary<string, string>(mediaSource.RequiredHttpHeaders ?? [], StringComparer.OrdinalIgnoreCase);
        _nativeSpeed = mediaSource.ReadAtNativeFramerate;
        _ffmpegPath = ffmpegPath;
        _httpClientFactory = httpClientFactory;
        _appHost = appHost;
        _logger = logger;

        var folder = Path.Combine(config.GetTranscodePath(), "livetv");
        Directory.CreateDirectory(folder);
        _buffer = new ChannelBuffer(Path.Combine(folder, UniqueId), BufferBytes);
    }

    /// <inheritdoc />
    public event EventHandler? Ended;

    /// <inheritdoc />
    public int ConsumerCount { get; set; }

    /// <inheritdoc />
    public string? OriginalStreamId { get; set; }

    /// <inheritdoc />
    public string TunerHostId { get; }

    /// <inheritdoc />
    public bool EnableStreamSharing => IsRunning;

    /// <inheritdoc />
    public MediaSourceInfo MediaSource { get; set; }

    /// <inheritdoc />
    public string UniqueId { get; } = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public int Readers => _buffer.Readers;

    /// <inheritdoc />
    public bool IsRunning => Volatile.Read(ref _isRunning) == 1;

    /// <inheritdoc />
    public async Task Open(CancellationToken openCancellationToken)
    {
        Volatile.Write(ref _isRunning, 1);
        _lastData = Environment.TickCount64;
        _ = Task.Run(FetchAsync, CancellationToken.None);
        try
        {
            await _started.Task.WaitAsync(TimeSpan.FromSeconds(20), openCancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            await Close().ConfigureAwait(false);
            throw;
        }

        // From here on the channel is this server's. Apps get it through the server's normal streaming, which also works for
        // someone away from home; the address here is only for the server itself
        MediaSource.Path = _appHost.GetApiUrlForLocalAccess() + "/LiveTv/LiveStreamFiles/" + UniqueId + "/stream.ts";
        MediaSource.Protocol = MediaProtocol.Http;
        MediaSource.Container = "ts";
        MediaSource.IsRemote = false;
        MediaSource.ReadAtNativeFramerate = false;
        MediaSource.RequiresLooping = false;
        MediaSource.RequiredHttpHeaders = [];
        MediaSource.SupportsDirectPlay = false;
        MediaSource.SupportsDirectStream = true;
        _ = Task.Run(WatchAsync, CancellationToken.None);
    }

    /// <inheritdoc />
    public Task Close()
    {
        Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void CloseWhenUnused()
    {
        ConsumerCount = 0;
        if (Readers == 0)
        {
            Stop();
            return;
        }

        Interlocked.Exchange(ref _goodbyeAt, Environment.TickCount64);
    }

    /// <inheritdoc />
    public Stream GetStream() => _buffer.OpenReader(TimeSpan.FromSeconds(4));

    /// <inheritdoc />
    public void Dispose()
    {
        if (!_isDisposed)
        {
            _isDisposed = true;
            Stop();
        }
    }

    private void Stop()
    {
        if (Interlocked.Exchange(ref _isRunning, 0) == 0)
        {
            return;
        }

        _logger.LogInformation("Live channel {Id} stopped, its connection is free again", UniqueId);
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already stopped
        }

        _buffer.Finish();
        Ended?.Invoke(this, EventArgs.Empty);
    }

    // Stops the channel when nobody is left
    private async Task WatchAsync()
    {
        var lastRead = Environment.TickCount64;
        while (IsRunning)
        {
            await Task.Delay(200).ConfigureAwait(false);
            var now = Environment.TickCount64;
            if (Readers > 0)
            {
                lastRead = now;
                var goodbye = Interlocked.Read(ref _goodbyeAt);
                if (goodbye > 0 && now - goodbye > _goodbyeTime.TotalMilliseconds)
                {
                    // Somebody is still watching, so the count was wrong
                    Interlocked.Exchange(ref _goodbyeAt, 0);
                    ConsumerCount = Math.Max(ConsumerCount, Readers);
                }
            }
            else if ((Interlocked.Read(ref _goodbyeAt) > 0 && ConsumerCount <= 0) || now - lastRead > _unusedTime.TotalMilliseconds)
            {
                Stop();
            }
        }
    }

    private async Task FetchAsync()
    {
        var wait = 0;
        var opened = Environment.TickCount64;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var before = Environment.TickCount64;
                try
                {
                    _aligner.Reset();
                    await FetchOnceAsync(_stop.Token).ConfigureAwait(false);
                    _logger.LogInformation("Live channel {Id}: the provider ended the connection, connecting again", UniqueId);
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (!_started.Task.IsCompleted)
                    {
                        // The provider can take a few seconds to notice that the channel before this one was let go
                        if (IsRefusal(ex) && Environment.TickCount64 - opened < _refusalTime.TotalMilliseconds)
                        {
                            await Task.Delay(700, _stop.Token).ConfigureAwait(false);
                            continue;
                        }

                        _started.TrySetException(ex);
                        return;
                    }

                    _logger.LogWarning("Live channel {Id}: {Message} Connecting again", UniqueId, ex.Message);
                }

                if (!_started.Task.IsCompleted)
                {
                    _started.TrySetException(new EndOfStreamException("The channel sent no video."));
                    return;
                }

                if (Environment.TickCount64 - Interlocked.Read(ref _lastData) > _giveUpTime.TotalMilliseconds)
                {
                    _logger.LogWarning("Live channel {Id}: no video for a minute, giving up", UniqueId);
                    return;
                }

                // Straight away if it was sending (some providers only send a few seconds at a time), else slower and slower
                wait = Interlocked.Read(ref _lastData) > before ? 100 : Math.Min(5_000, Math.Max(250, wait * 2));
                await Task.Delay(wait, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped
        }
        finally
        {
            Stop();

            // Readers that are still at the end of the video can finish it
            for (var i = 0; i < 60 && Readers > 0; i++)
            {
                await Task.Delay(1000).ConfigureAwait(false);
            }

            _buffer.Dispose();
            _stop.Dispose();
        }
    }

    private static bool IsRefusal(Exception ex)
        => ex is HttpRequestException { StatusCode: { } status } && (int)status is 401 or 403 or 406 or 423 or 429 or 456 or 458 or 503 or 509;

    private async Task FetchOnceAsync(CancellationToken cancellationToken)
    {
        if (!_isHttp)
        {
            await FetchWithFfmpegAsync(_address, true, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Look at what comes back instead of asking first: some providers count every request as a connection
        Uri finalAddress;
        string? playlist = null;
        using (var request = new HttpRequestMessage(HttpMethod.Get, _address))
        {
            foreach (var header in _headers)
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            using var connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connecting.CancelAfter(_silenceTime);
            using var response = await _httpClientFactory.CreateClient(NamedClient.Default).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connecting.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            finalAddress = response.RequestMessage?.RequestUri ?? new Uri(_address);
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var start = new byte[ChannelBuffer.PacketSize * 8];
                var length = await stream.ReadAtLeastAsync(start, start.Length, false, connecting.Token).ConfigureAwait(false);
                if (Encoding.ASCII.GetString(start, 0, Math.Min(length, 64)).Contains("#EXTM3U", StringComparison.Ordinal))
                {
                    playlist = await ReadTextAsync(start.AsMemory(0, length), stream, connecting.Token).ConfigureAwait(false);
                }
                else if (_ffmpegPath is null || IsTransportStream(start.AsSpan(0, length)))
                {
                    Take(start.AsSpan(0, length));
                    await CopyAsync(stream, cancellationToken).ConfigureAwait(false);
                    return;
                }
            }
        }

        // Something else: ffmpeg repackages it, without changing the picture or sound
        var best = playlist is null ? null : HlsPlaylist.FindBest(playlist, finalAddress);
        var hasChoices = playlist is not null && playlist.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal);
        await FetchWithFfmpegAsync(best?.AbsoluteUri ?? _address, best is not null || !hasChoices, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsTransportStream(ReadOnlySpan<byte> start)
    {
        for (var i = 0; i < ChannelBuffer.PacketSize && i + (ChannelBuffer.PacketSize * 3) < start.Length; i++)
        {
            if (start[i] == 0x47 && start[i + ChannelBuffer.PacketSize] == 0x47 && start[i + (ChannelBuffer.PacketSize * 2)] == 0x47 && start[i + (ChannelBuffer.PacketSize * 3)] == 0x47)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<string> ReadTextAsync(ReadOnlyMemory<byte> start, Stream stream, CancellationToken cancellationToken)
    {
        const int Limit = 1024 * 1024;
        using var all = new MemoryStream();
        all.Write(start.Span);
        var buffer = new byte[16 * 1024];
        int read;
        while (all.Length < Limit && (read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            all.Write(buffer.AsSpan(0, read));
        }

        return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
    }

    private async Task FetchWithFfmpegAsync(string address, bool takeAllSound, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_ffmpegPath))
        {
            throw new InvalidOperationException("This channel can't be repackaged.");
        }

        List<string> arguments = ["-hide_banner", "-loglevel", "error", "-nostdin"];
        if (_isHttp)
        {
            if (_headers.TryGetValue("User-Agent", out var agent))
            {
                arguments.AddRange(["-user_agent", agent]);
            }

            var others = string.Concat(_headers.Where(h => !h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)).Select(h => h.Key + ": " + h.Value + "\r\n"));
            if (others.Length > 0)
            {
                arguments.AddRange(["-headers", others]);
            }
        }

        if (_nativeSpeed)
        {
            arguments.Add("-re");
        }

        arguments.AddRange(["-fflags", "+genpts+discardcorrupt", "-i", address]);
        if (takeAllSound)
        {
            arguments.AddRange(["-map", "0:v:0?", "-map", "0:a?"]);
        }

        arguments.AddRange(["-c", "copy", "-sn", "-dn", "-muxdelay", "0", "-muxpreload", "0", "-mpegts_flags", "+resend_headers+initial_discontinuity", "-f", "mpegts", "pipe:1"]);
        using var process = new Process { StartInfo = new ProcessStartInfo(_ffmpegPath, arguments) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true } };
        process.Start();
        try
        {
            await CopyAsync(process.StandardOutput.BaseStream, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                process.Kill(true);
            }
            catch (InvalidOperationException)
            {
                // Already gone
            }
        }
    }

    private async Task CopyAsync(Stream from, CancellationToken cancellationToken)
    {
        var buffer = new byte[ChannelBuffer.PacketSize * 512];
        while (true)
        {
            // A provider that goes quiet without hanging up would freeze everyone
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            silence.CancelAfter(_silenceTime);
            int read;
            try
            {
                // Waited for separately, as reading from another program can't always be broken off
                read = await from.ReadAsync(buffer, silence.Token).AsTask().WaitAsync(silence.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("The provider stopped sending.");
            }

            if (read == 0)
            {
                return;
            }

            Take(buffer.AsSpan(0, read));
        }
    }

    private void Take(ReadOnlySpan<byte> data)
        => _aligner.Add(data, packets =>
        {
            _buffer.Write(packets);
            Interlocked.Exchange(ref _lastData, Environment.TickCount64);
            _started.TrySetResult();
        });
}
