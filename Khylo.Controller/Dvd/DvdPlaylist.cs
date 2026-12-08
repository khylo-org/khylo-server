using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Khylo.Model.Dto;

namespace Khylo.Controller.Dvd;

/// <summary>
/// Writes the list ffmpeg plays a DVD title from. ffmpeg can't jump around in this kind of video past 2 GB (it reads
/// everything from the start instead, which takes minutes), and it loses track when a disc's clock starts again. So the
/// title is listed in pieces that avoid both, with its tracks named so they always have the same numbers.
/// </summary>
public static class DvdPlaylist
{
    /// <summary>What to tell ffmpeg before the list. It only follows a list into a disc image if told it may.</summary>
    public const string Options = "-protocol_whitelist file,subfile,concat,crypto,data -f concat -safe 0";

    private const int Sector = DvdDisc.Sector;
    private const long PieceBytes = 1_800_000_000 / Sector * Sector;

    // Part of the file's name, so a list written by an older Khylo isn't used
    private const string Version = "v2";

    /// <summary>Gets the list for a disc title, writing it if needed.</summary>
    /// <param name="source">The media source.</param>
    /// <param name="path">The disc's path, for callers whose media source doesn't carry it.</param>
    /// <param name="cachePath">The server's cache folder.</param>
    /// <returns>The list's path, or null when this isn't a readable DVD title.</returns>
    public static string? GetFile(MediaSourceInfo? source, string? path, string cachePath)
    {
        var discPath = string.IsNullOrEmpty(source?.Path) ? path : source!.Path;
        if (!DvdPlayback.IsDisc(source) || DvdPlayback.IsMenu(source!.Id) || string.IsNullOrEmpty(discPath))
        {
            return null;
        }

        var disc = DvdDisc.TryOpen(discPath);
        var title = disc is null || disc.IsScrambled ? null : DvdPlayback.GetTitle(disc, source.Id);
        if (title is null || title.Segments.Count == 0)
        {
            return null;
        }

        // The same disc can be asked for with or without an item, so the name comes from the disc itself
        var name = DvdPlayback.CacheKey(new MediaSourceInfo { Id = string.Create(CultureInfo.InvariantCulture, $"dvd{Hash(discPath):x16}-t{title.Number}"), Path = discPath });
        var file = Path.Join(cachePath, "concat", string.Create(CultureInfo.InvariantCulture, $"{name}_{Version}.ffconcat"));
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = string.Create(CultureInfo.InvariantCulture, $"{file}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temp, Write(title));
            File.Move(temp, file, true);
        }

        return file;
    }

    /// <summary>Writes a title's list.</summary>
    /// <param name="title">The title.</param>
    /// <returns>The list, as ffmpeg's concat format.</returns>
    internal static string Write(DvdTitle title)
    {
        var list = new StringBuilder("ffconcat version 1.0\n");
        AddStream(list, 0x1BF, "dvd_nav_packet", null);
        AddStream(list, 0x1E0, "mpeg2video", null);
        foreach (var audio in title.Audio.DistinctBy(a => a.StreamId))
        {
            AddStream(list, audio.StreamId, audio.Codec, null);
        }

        var colors = "size: " + title.Width.ToString(CultureInfo.InvariantCulture) + "x" + title.Height.ToString(CultureInfo.InvariantCulture)
            + "\npalette: " + string.Join(", ", title.Palette.Select(c => c.ToString("x6", CultureInfo.InvariantCulture))) + "\n";
        foreach (var subtitle in title.Subtitles.DistinctBy(s => s.StreamId))
        {
            AddStream(list, subtitle.StreamId, "dvd_subtitle", title.Palette.Count == 16 ? colors : null);
        }

        foreach (var run in GetRuns(title.Segments))
        {
            foreach (var piece in Cut(run))
            {
                var urls = piece.Parts.Select(p => DvdDisc.SubfileUrl(p.Path, p.Start, p.Start + p.Length)).ToArray();
                var url = urls.Length == 1 ? urls[0] : "concat:" + string.Join('|', urls);
                list.Append("file '").Append(url.Replace("'", @"'\''", StringComparison.Ordinal)).Append("'\n");
                if (piece.Clock is { } clock)
                {
                    list.Append(CultureInfo.InvariantCulture, $"inpoint {clock:0.000000}\n");
                }

                list.Append(CultureInfo.InvariantCulture, $"duration {piece.Seconds:0.000000}\n");
            }
        }

        return list.ToString();
    }

    private static void AddStream(StringBuilder list, int id, string codec, string? extra)
    {
        list.Append(CultureInfo.InvariantCulture, $"stream\nexact_stream_id {id}\nstream_codec {codec}\n");
        if (extra is not null)
        {
            list.Append("stream_extradata ").Append(Convert.ToHexString(Encoding.ASCII.GetBytes(extra))).Append('\n');
        }
    }

    private static ulong Hash(string text)
    {
        // FNV-1a: only to tell discs apart in the cache
        var hash = 14695981039346656037UL;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        return hash;
    }

    // Stretches through which the disc's clock runs on
    private static List<List<DvdSegment>> GetRuns(IReadOnlyList<DvdSegment> segments)
    {
        var runs = new List<List<DvdSegment>>();
        foreach (var segment in segments)
        {
            if (runs.Count == 0 || segment.RestartsClock)
            {
                runs.Add([]);
            }

            runs[^1].Add(segment);
        }

        return runs;
    }

    private static List<(List<(string Path, long Start, long Length)> Parts, double? Clock, double Seconds)> Cut(List<DvdSegment> run)
    {
        var total = run.Sum(s => s.Length);
        var seconds = run.Sum(s => s.Seconds);
        var first = FindClock(run, 0);
        var cuts = new List<(long At, double? Clock)> { (0, first?.At == 0 ? first.Value.Clock : null) };
        while (cuts[^1].Clock is { } last && total - cuts[^1].At > PieceBytes + (PieceBytes / 10))
        {
            if (FindClock(run, cuts[^1].At + PieceBytes) is not { } next || next.Clock <= last)
            {
                break;
            }

            cuts.Add(next);
        }

        var pieces = new List<(List<(string Path, long Start, long Length)> Parts, double? Clock, double Seconds)>();
        for (var i = 0; i < cuts.Count; i++)
        {
            var isLast = i == cuts.Count - 1;
            var length = isLast
                ? seconds - ((cuts[i].Clock - cuts[0].Clock) ?? 0)
                : cuts[i + 1].Clock!.Value - cuts[i].Clock!.Value;
            pieces.Add((Slice(run, cuts[i].At, isLast ? total : cuts[i + 1].At), cuts[i].Clock, Math.Max(0.04, length)));
        }

        return pieces;
    }

    private static List<(string Path, long Start, long Length)> Slice(List<DvdSegment> run, long from, long to)
    {
        var parts = new List<(string Path, long Start, long Length)>();
        long position = 0;
        foreach (var segment in run)
        {
            var start = Math.Max(from, position);
            var end = Math.Min(to, position + segment.Length);
            if (start < end)
            {
                parts.Add((segment.Path, segment.Start + start - position, end - start));
            }

            position += segment.Length;
        }

        return parts;
    }

    // The first place from here on where video can start, and what the disc's clock says there
    private static (long At, double? Clock)? FindClock(List<DvdSegment> run, long from)
    {
        var pack = new byte[Sector];
        var looked = 0;
        try
        {
            foreach (var part in Slice(run, from, long.MaxValue))
            {
                using var file = new FileStream(part.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024);
                file.Seek(part.Start, SeekOrigin.Begin);
                for (long o = 0; o + Sector <= part.Length; o += Sector, from += Sector)
                {
                    file.ReadExactly(pack);
                    if (pack[0x26] == 0 && pack[0x27] == 0 && pack[0x28] == 1 && pack[0x29] == 0xBF && pack[0x2C] == 0 && pack[0x400] == 0 && pack[0x403] == 0xBF)
                    {
                        const int Time = 0x2D + 0x0C;
                        return (from, (((uint)pack[Time] << 24) | ((uint)pack[Time + 1] << 16) | ((uint)pack[Time + 2] << 8) | pack[Time + 3]) / 90000.0);
                    }

                    if (++looked > 8192)
                    {
                        return null;
                    }
                }
            }
        }
        catch (IOException)
        {
            // Not cut here
        }

        return null;
    }
}
