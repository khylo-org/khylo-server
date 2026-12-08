using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Khylo.Controller.Dvd;

/// <summary>Makes a disc's menu video playable everywhere, a piece at a time, and keeps what it made in the cache.</summary>
public static class DvdMenuVideo
{
    // A menu is small, so two at a time never gets in the way of a film
    private static readonly SemaphoreSlim _turns = new(2, 2);
    private static readonly ConcurrentDictionary<string, Task<bool>> _running = new(StringComparer.Ordinal);

    /// <summary>Gets a piece of menu video as a file an app can show.</summary>
    /// <param name="encoderPath">Where ffmpeg is.</param>
    /// <param name="cacheFolder">The folder to keep the files in.</param>
    /// <param name="discKey">A name for the disc that changes when the disc does.</param>
    /// <param name="disc">The disc.</param>
    /// <param name="cell">The piece of menu video.</param>
    /// <param name="still">True for just its picture (JPEG), false for the video (MP4).</param>
    /// <param name="cancellationToken">Stops waiting. The file is still finished, as it'll be wanted again.</param>
    /// <returns>The file, or null when it can't be made.</returns>
    public static async Task<string?> GetAsync(string encoderPath, string cacheFolder, string discKey, DvdDisc disc, string? cell, bool still, CancellationToken cancellationToken)
    {
        if (DvdMenuPlayer.GetVideo(disc, cell, still) is not { } video)
        {
            return null;
        }

        var file = Path.Combine(cacheFolder, string.Create(CultureInfo.InvariantCulture, $"{discKey}_menu_{cell}.{(still ? "jpg" : "mp4")}"));
        if (File.Exists(file))
        {
            return file;
        }

        var made = _running.GetOrAdd(file, f => Task.Run(() => MakeAsync(encoderPath, f, GetArguments(video, still)), CancellationToken.None));
        try
        {
            return await made.WaitAsync(cancellationToken).ConfigureAwait(false) ? file : null;
        }
        finally
        {
            if (made.IsCompleted)
            {
                _running.TryRemove(file, out _);
            }
        }
    }

    /// <summary>Gets what to tell ffmpeg, up to the name of the file to write.</summary>
    /// <param name="video">The video.</param>
    /// <param name="still">True for just its picture.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> GetArguments((IReadOnlyList<DvdSegment> Segments, int Width, int Height, double Seconds) video, bool still)
    {
        var urls = video.Segments.Select(s => s.ToFfmpegUrl()).ToArray();
        var picture = string.Create(CultureInfo.InvariantCulture, $"bwdif=mode=send_frame:deint=interlaced,scale={video.Width}:{video.Height},setsar=1");
        List<string> arguments =
        [
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-fflags", "+genpts", "-probesize", "20M", "-analyzeduration", "20M",
            "-f", "mpeg", "-i", urls.Length == 1 ? urls[0] : "concat:" + string.Join('|', urls),
            "-map", "0:v:0", "-vf", picture, "-sn", "-dn"
        ];
        arguments.AddRange(still
            ? ["-an", "-frames:v", "1", "-q:v", "2", "-f", "mjpeg"]
            :
            [
                "-map", "0:a:0?", "-t", "900", "-threads", "2",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-ac", "2", "-ar", "48000", "-b:a", "192k",
                "-movflags", "+faststart", "-f", "mp4"
            ]);
        return arguments;
    }

    private static async Task<bool> MakeAsync(string encoderPath, string file, IReadOnlyList<string> arguments)
    {
        await _turns.WaitAsync().ConfigureAwait(false);
        var unfinished = file + ".tmp";
        try
        {
            if (File.Exists(file))
            {
                return true;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var process = new Process { StartInfo = new ProcessStartInfo(encoderPath, arguments.Append(unfinished)) { UseShellExecute = false, CreateNoWindow = true } };
            process.Start();
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                await process.WaitForExitAsync().ConfigureAwait(false);
                return false;
            }

            if (process.ExitCode != 0 || !File.Exists(unfinished) || new FileInfo(unfinished).Length == 0)
            {
                return false;
            }

            File.Move(unfinished, file, true);
            return true;
        }
        catch (Exception)
        {
            // The app shows the menu without this piece
            return false;
        }
        finally
        {
            _turns.Release();
            try
            {
                File.Delete(unfinished);
            }
            catch (Exception)
            {
                // The cache cleanup takes it later
            }
        }
    }
}
