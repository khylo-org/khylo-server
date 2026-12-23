using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Khylo.LiveTv.Sharing;

/// <summary>Reads what is needed from an HLS playlist.</summary>
public static partial class HlsPlaylist
{
    /// <summary>
    /// Finds the best quality in a playlist that offers several. ffmpeg would fetch all of them at once.
    /// </summary>
    /// <param name="text">The playlist.</param>
    /// <param name="address">Where it came from.</param>
    /// <returns>The best one's address, or null when there is nothing to choose (or the sound comes separately).</returns>
    public static Uri? FindBest(string text, Uri address)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Any(l => l.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal) && l.Contains("TYPE=AUDIO", StringComparison.Ordinal) && l.Contains("URI=", StringComparison.Ordinal)))
        {
            return null;
        }

        var best = -1L;
        Uri? found = null;
        for (var i = 0; i + 1 < lines.Length; i++)
        {
            if (!lines[i].StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal) || lines[i + 1].StartsWith('#'))
            {
                continue;
            }

            var match = Bandwidth().Match(lines[i]);
            var size = match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

            // A variant address is handed straight to ffmpeg's -i, and ffmpeg can open file:, gopher:,
            // concat: and the like. Only ever follow a web address, so a provider (or anyone tampering
            // with a plain-HTTP playlist) can't point the server at a local file or an internal service.
            if (size > best
                && Uri.TryCreate(address, lines[i + 1], out var variant)
                && (variant.Scheme == Uri.UriSchemeHttp || variant.Scheme == Uri.UriSchemeHttps))
            {
                best = size;
                found = variant;
            }
        }

        return found;
    }

    [GeneratedRegex("[:,]BANDWIDTH=([0-9]+)")]
    private static partial Regex Bandwidth();
}
