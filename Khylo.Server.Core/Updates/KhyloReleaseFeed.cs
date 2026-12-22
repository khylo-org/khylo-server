using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Khylo.Server.Core.Updates;

/// <summary>
/// Reading Khylo's public release page: which build is newest on a channel, whether it's newer than the running
/// one, and the checksum that goes with a download. Pure logic, no network.
/// </summary>
public static class KhyloReleaseFeed
{
    /// <summary>The only place downloads are accepted from.</summary>
    public const string DownloadPrefix = "https://github.com/khylo-org/khylo/releases/download/";

    /// <summary>
    /// The release's checksum list.
    /// </summary>
    public const string ChecksumsAsset = "SHA256SUMS.txt";

    /// <summary>
    /// The signature of the checksum list, made with Khylo's private key when the release is published.
    /// </summary>
    public const string SignatureAsset = "SHA256SUMS.txt.sig";

    /// <summary>
    /// How the name of every server download starts: the installers, the .deb, the .tar.gz files and the Docker files.
    /// </summary>
    public const string ServerAssetPrefix = "khylo-server";

    private static readonly System.Text.RegularExpressions.Regex _tagPattern = new(
        @"^(DEV-)?V[0-9]{2}\.[0-9]{2}\.[0-9]{2,3}(\.[0-9]{2})?\z",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Says whether a release name is a real Khylo build number: V26.12.17, or one of the shapes used before it
    /// (DEV-V26.11.08.11, V26.11.08.11 and DEV-V26.10.101), which installed servers can still be on. Nothing else is allowed into file names or the update script.
    /// </summary>
    /// <param name="tag">The release name.</param>
    /// <returns>True for a build number.</returns>
    public static bool IsValidTag([NotNullWhen(true)] string? tag) => tag is not null && _tagPattern.IsMatch(tag);

    /// <summary>
    /// Says whether a build number is one of the old development builds, which carried their channel in the name. Every build
    /// since V26.12.17 is told apart by the release page's own pre-release mark instead.
    /// </summary>
    /// <param name="build">The build.</param>
    /// <returns>True for a name that starts with DEV-.</returns>
    public static bool IsOldDevName(string build) => build.StartsWith("DEV-", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The version part of a build number, as it is in the names of the downloads: V26.12.17 becomes 26.12.17.
    /// </summary>
    /// <param name="build">The build.</param>
    /// <returns>The version.</returns>
    public static string VersionOf(string build) => (IsOldDevName(build) ? build[4..] : build).TrimStart('V', 'v');

    /// <summary>
    /// Reads the release list.
    /// </summary>
    /// <param name="json">GitHub's answer for the releases of a repository.</param>
    /// <param name="channel">"stable" takes only finished releases; "dev" takes every build.</param>
    /// <returns>The releases on that channel, newest first.</returns>
    public static IReadOnlyList<Release> Parse(string json, string channel)
    {
        var releases = new List<Release>();
        using var doc = JsonDocument.Parse(json);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("draft", out var draft) && draft.GetBoolean())
            {
                continue;
            }

            var tag = item.GetProperty("tag_name").GetString() ?? string.Empty;
            var isDevBuild = IsOldDevName(tag) || (item.TryGetProperty("prerelease", out var pre) && pre.GetBoolean());
            if (IsStable(channel) && isDevBuild)
            {
                continue;
            }

            var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (item.TryGetProperty("assets", out var list))
            {
                foreach (var asset in list.EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString();
                    var url = asset.GetProperty("browser_download_url").GetString();
                    if (name is not null && url is not null)
                    {
                        assets[name] = url;
                    }
                }
            }

            DateTime? published = item.TryGetProperty("published_at", out var at) && at.ValueKind == JsonValueKind.String
                && DateTime.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
                    ? parsed
                    : null;
            releases.Add(new Release(
                tag,
                item.TryGetProperty("body", out var body) ? body.GetString() ?? string.Empty : string.Empty,
                item.TryGetProperty("html_url", out var html) ? html.GetString() ?? string.Empty : string.Empty,
                published,
                assets,
                isDevBuild));
        }

        return releases.OrderByDescending(r => Key(r.Tag), VersionComparer.Instance).ToList();
    }

    /// <summary>
    /// Finds the newest release that carries this server's own download. Every Khylo app publishes to the same release page, and
    /// each app has its own build number, so the newest release can be for another app only (the Windows app, say). A server must
    /// never offer that as its own update: no download for it, no update.
    /// </summary>
    /// <param name="releases">The releases, newest first (as <see cref="Parse"/> gives them).</param>
    /// <param name="ownFile">The file this server updates from, for a release's build; null where this install doesn't install
    /// updates itself (Docker), where any server download counts instead.</param>
    /// <returns>The release, or null when no release has a download for this server.</returns>
    public static Release? NewestWithServerDownload(IEnumerable<Release> releases, Func<string, string?> ownFile)
    {
        foreach (var release in releases)
        {
            var file = ownFile(release.Tag);
            var hasDownload = file is null
                ? release.Assets.Keys.Any(name => name.StartsWith(ServerAssetPrefix, StringComparison.OrdinalIgnoreCase))
                : release.Assets.ContainsKey(file)
                    && release.Assets.ContainsKey(ChecksumsAsset)
                    && release.Assets.ContainsKey(SignatureAsset);
            if (hasDownload)
            {
                return release;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a build is newer than another.
    /// </summary>
    /// <param name="candidate">The build on offer.</param>
    /// <param name="current">The running build.</param>
    /// <returns>True when the candidate is newer.</returns>
    public static bool IsNewer(string candidate, string current)
        => VersionComparer.Instance.Compare(Key(candidate), Key(current)) > 0;

    /// <summary>
    /// Turns a build name into its numbers: V26.12.17 becomes 26, 12, 17, and the older DEV-V26.11.04.02 becomes 26, 11, 4, 2.
    /// </summary>
    /// <param name="build">The build name.</param>
    /// <returns>The numbers in it.</returns>
    public static int[] Key(string build)
        => System.Text.RegularExpressions.Regex.Matches(build ?? string.Empty, "[0-9]+")
            .Select(m => int.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .ToArray();

    /// <summary>
    /// Takes just the "What's new in this build" part out of a release's description (the rest is download buttons and
    /// notes) and turns it into plain text, one line per item.
    /// </summary>
    /// <param name="body">The release description.</param>
    /// <returns>The plain text, or nothing if the description has no such part.</returns>
    public static string WhatsNew(string body)
    {
        var lines = (body ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, l => l.StartsWith("## What's new", StringComparison.OrdinalIgnoreCase));
        if (start < 0)
        {
            return string.Empty;
        }

        var result = new List<string>();
        for (var i = start + 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith("Full list:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("## ", StringComparison.Ordinal))
            {
                break;
            }

            if (line.Length > 0)
            {
                result.Add(Plain(line));
            }
        }

        return string.Join('\n', result);
    }

    /// <summary>
    /// Finds the checksum of a file in a SHA256SUMS list ("hash  file" per line).
    /// </summary>
    /// <param name="sums">The list.</param>
    /// <param name="fileName">The file.</param>
    /// <returns>The checksum in lower case, or null if the file isn't listed.</returns>
    public static string? ChecksumFor(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && string.Equals(parts[1].TrimStart('*').Trim(), fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0].ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>
    /// Gets whether a channel name means finished releases only.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>True for stable (anything that isn't "dev").</returns>
    public static bool IsStable(string channel) => !string.Equals(channel, "dev", StringComparison.OrdinalIgnoreCase);

    private static string Plain(string line)
    {
        var noBold = System.Text.RegularExpressions.Regex.Replace(line, @"\*\*(.+?)\*\*", "$1");
        return System.Text.RegularExpressions.Regex.Replace(noBold, @"\[([^\]]+)\]\([^)]+\)", "$1");
    }

    /// <summary>
    /// A release on the page.
    /// </summary>
    /// <param name="Tag">The build, for example V26.12.17.</param>
    /// <param name="Notes">What's new.</param>
    /// <param name="Url">The release's page.</param>
    /// <param name="PublishedAt">When it was published.</param>
    /// <param name="Assets">File name to download address.</param>
    /// <param name="IsDev">Whether it is a Dev build (marked as a pre-release) rather than a finished, Stable one.</param>
    public sealed record Release(string Tag, string Notes, string Url, DateTime? PublishedAt, IReadOnlyDictionary<string, string> Assets, bool IsDev);

    private sealed class VersionComparer : IComparer<int[]>
    {
        public static readonly VersionComparer Instance = new();

        public int Compare(int[]? x, int[]? y)
        {
            x ??= [];
            y ??= [];
            for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                var a = i < x.Length ? x[i] : 0;
                var b = i < y.Length ? y[i] : 0;
                if (a != b)
                {
                    return a.CompareTo(b);
                }
            }

            return 0;
        }
    }
}
