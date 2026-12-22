using System.Linq;
using Khylo.Server.Core.Updates;
using Xunit;

namespace Khylo.Server.Implementations.Tests.Updates;

public class KhyloReleaseFeedTests
{
    private const string Feed = """
        [
          { "tag_name": "DEV-V26.11.04.01", "prerelease": false, "draft": false, "body": "dev one", "html_url": "u1", "published_at": "2026-11-04T10:00:00Z",
            "assets": [ { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/khylo-org/khylo/releases/download/DEV-V26.11.04.01/SHA256SUMS.txt" } ] },
          { "tag_name": "DEV-V26.11.04.10", "prerelease": false, "draft": false, "body": "dev ten", "html_url": "u2", "published_at": "2026-11-04T12:00:00Z", "assets": [] },
          { "tag_name": "DEV-V26.11.05.01", "prerelease": false, "draft": true, "body": "a draft", "html_url": "u3", "assets": [] },
          { "tag_name": "V26.12.1", "prerelease": false, "draft": false, "body": "stable", "html_url": "u4", "assets": [] },
          { "tag_name": "V27.1.0-rc1", "prerelease": true, "draft": false, "body": "pre", "html_url": "u5", "assets": [] }
        ]
        """;

    [Fact]
    public void Parse_StableChannel_OnlyFinishedReleases()
    {
        var releases = KhyloReleaseFeed.Parse(Feed, "stable");

        Assert.Equal(["V26.12.1"], releases.Select(r => r.Tag));
    }

    [Fact]
    public void Parse_DevChannel_TakesEveryBuildExceptDraftsNewestFirst()
    {
        var releases = KhyloReleaseFeed.Parse(Feed, "dev");

        // A build number of ten is newer than one, not older (compared as numbers, not text)
        Assert.Equal(["V27.1.0-rc1", "V26.12.1", "DEV-V26.11.04.10", "DEV-V26.11.04.01"], releases.Select(r => r.Tag));
    }

    [Fact]
    public void Parse_ReadsAssetsAndDates()
    {
        var release = KhyloReleaseFeed.Parse(Feed, "dev").Single(r => r.Tag == "DEV-V26.11.04.01");

        Assert.Equal("https://github.com/khylo-org/khylo/releases/download/DEV-V26.11.04.01/SHA256SUMS.txt", release.Assets["SHA256SUMS.txt"]);
        Assert.Equal(2026, release.PublishedAt?.Year);
    }

    [Theory]
    [InlineData("DEV-V26.11.04.02", "DEV-V26.11.04.01", true)]
    [InlineData("DEV-V26.11.04.01", "DEV-V26.11.04.01", false)]
    [InlineData("DEV-V26.11.04.01", "DEV-V26.11.04.02", false)]
    [InlineData("DEV-V26.11.05.01", "DEV-V26.11.04.09", true)]
    [InlineData("DEV-V26.12.01.01", "DEV-V26.11.30.09", true)]
    [InlineData("DEV-V26.11.04.10", "DEV-V26.11.04.09", true)]
    // Year, month and build of the month (from December 2026) against each other and against the older names
    [InlineData("V26.12.17", "DEV-V26.12.16.01", true)]
    [InlineData("V26.12.17", "DEV-V26.10.101", true)]
    [InlineData("DEV-V26.12.16.01", "V26.12.17", false)]
    [InlineData("V26.12.18", "V26.12.17", true)]
    [InlineData("V26.12.100", "V26.12.99", true)]
    [InlineData("V27.01.01", "V26.12.31", true)]
    [InlineData("V26.12.17", "V26.12.17", false)]
    public void IsNewer_ComparesBuildNumbersAsNumbers(string candidate, string current, bool expected)
        => Assert.Equal(expected, KhyloReleaseFeed.IsNewer(candidate, current));

    [Theory]
    [InlineData("V26.12.17", "26.12.17")]
    [InlineData("DEV-V26.12.16.01", "26.12.16.01")]
    public void VersionOf_IsTheNumberInTheDownloads(string build, string expected)
        => Assert.Equal(expected, KhyloReleaseFeed.VersionOf(build));

    // The number doesn't say Dev or Stable any more; the release page's pre-release mark does
    [Fact]
    public void Parse_ADevBuildIsAPreRelease()
    {
        const string Page = """
            [
              { "tag_name": "V26.12.18", "prerelease": true, "assets": [] },
              { "tag_name": "V26.12.17", "prerelease": false, "assets": [] },
              { "tag_name": "DEV-V26.12.16.01", "prerelease": false, "assets": [] }
            ]
            """;

        Assert.Equal(["V26.12.17"], KhyloReleaseFeed.Parse(Page, "stable").Select(r => r.Tag));
        Assert.Equal([true, false, true], KhyloReleaseFeed.Parse(Page, "dev").Select(r => r.IsDev));
    }

    // The release page is shared by every Khylo app and each has its own build number: a newer release made for another app
    // (the Windows app) must not become this server's update
    private static string ReleaseJson(string tag, params string[] files)
        => "{ \"tag_name\": \"" + tag + "\", \"prerelease\": false, \"draft\": false, \"body\": \"\", \"html_url\": \"u\", \"assets\": ["
            + string.Join(",", files.Select(f => "{ \"name\": \"" + f + "\", \"browser_download_url\": \"https://github.com/khylo-org/khylo/releases/download/" + tag + "/" + f + "\" }"))
            + "] }";

    private static KhyloReleaseFeed.Release[] Releases(params string[] items)
        => [.. KhyloReleaseFeed.Parse("[" + string.Join(",", items) + "]", "dev")];

    [Fact]
    public void NewestWithServerDownload_SkipsANewerReleaseThatIsOnlyForAnotherApp()
    {
        var releases = Releases(
            ReleaseJson("DEV-V26.12.16.01", "khylo-desktop-26.12.16.01-windows-x64-setup.exe", "SHA256SUMS.txt", "SHA256SUMS.txt.sig"),
            ReleaseJson("DEV-V26.12.09.02", "khylo-server-26.12.09.02-windows-x64-setup.exe", "khylo-desktop-26.12.09.02-windows-x64-setup.exe", "SHA256SUMS.txt", "SHA256SUMS.txt.sig"));

        var found = KhyloReleaseFeed.NewestWithServerDownload(releases, build => "khylo-server-" + build[5..] + "-windows-x64-setup.exe");

        Assert.Equal("DEV-V26.12.09.02", found?.Tag);
    }

    [Fact]
    public void NewestWithServerDownload_TakesTheNewestOneThatHasIt()
    {
        var releases = Releases(
            ReleaseJson("DEV-V26.12.20.01", "khylo-server-26.12.20.01-windows-x64-setup.exe", "SHA256SUMS.txt", "SHA256SUMS.txt.sig"),
            ReleaseJson("DEV-V26.12.16.01", "khylo-desktop-26.12.16.01-windows-x64-setup.exe", "SHA256SUMS.txt", "SHA256SUMS.txt.sig"),
            ReleaseJson("DEV-V26.12.09.02", "khylo-server-26.12.09.02-windows-x64-setup.exe", "SHA256SUMS.txt", "SHA256SUMS.txt.sig"));

        var found = KhyloReleaseFeed.NewestWithServerDownload(releases, build => "khylo-server-" + build[5..] + "-windows-x64-setup.exe");

        Assert.Equal("DEV-V26.12.20.01", found?.Tag);
    }

    [Fact]
    public void NewestWithServerDownload_NoReleaseHasIt_IsNothing()
    {
        var releases = Releases(
            ReleaseJson("DEV-V26.12.16.01", "khylo-desktop-26.12.16.01-windows-x64-setup.exe", "SHA256SUMS.txt", "SHA256SUMS.txt.sig"));

        Assert.Null(KhyloReleaseFeed.NewestWithServerDownload(releases, build => "khylo-server-" + build[5..] + "-windows-x64-setup.exe"));
    }

    [Fact]
    public void NewestWithServerDownload_NeedsTheChecksumsAndTheSignatureToo()
    {
        // A release still being uploaded (or never signed) can't be installed, so it isn't offered yet
        var releases = Releases(
            ReleaseJson("DEV-V26.12.20.01", "khylo-server-26.12.20.01-windows-x64-setup.exe"),
            ReleaseJson("DEV-V26.12.19.01", "khylo-server-26.12.19.01-windows-x64-setup.exe", "SHA256SUMS.txt"));

        Assert.Null(KhyloReleaseFeed.NewestWithServerDownload(releases, build => "khylo-server-" + build[5..] + "-windows-x64-setup.exe"));
    }

    [Fact]
    public void NewestWithServerDownload_WhereAnInstallDoesNotUpdateItself_AnyServerDownloadCounts()
    {
        // Docker has no file of its own to fetch, but still shouldn't be told about a release with nothing for servers in it
        var releases = Releases(
            ReleaseJson("DEV-V26.12.16.01", "khylo-desktop-26.12.16.01-windows-x64-setup.exe"),
            ReleaseJson("DEV-V26.12.09.02", "khylo-server-docker-26.12.09.02-amd64.tar"));

        var found = KhyloReleaseFeed.NewestWithServerDownload(releases, _ => null);

        Assert.Equal("DEV-V26.12.09.02", found?.Tag);
    }

    [Fact]
    public void ChecksumFor_FindsTheFileCaseInsensitively()
    {
        const string Sums = "AAAA1111  khylo-server-1-windows-x64-setup.exe\nbbbb2222 *khylo-server-1-linux.tar.gz\n";

        Assert.Equal("aaaa1111", KhyloReleaseFeed.ChecksumFor(Sums, "Khylo-Server-1-Windows-x64-Setup.exe"));
        Assert.Equal("bbbb2222", KhyloReleaseFeed.ChecksumFor(Sums, "khylo-server-1-linux.tar.gz"));
        Assert.Null(KhyloReleaseFeed.ChecksumFor(Sums, "missing.exe"));
    }

    [Theory]
    [InlineData("stable", true)]
    [InlineData("anything", true)]
    [InlineData("dev", false)]
    [InlineData("DEV", false)]
    public void IsStable_OnlyDevIsNotStable(string channel, bool expected)
        => Assert.Equal(expected, KhyloReleaseFeed.IsStable(channel));

    [Fact]
    public void WhatsNew_TakesOnlyThatPartAsPlainText()
    {
        const string Body = """
            **Dev build.** Newer.

            <p align="center">
            <a href="x"><img src="y"></a>
            </p>

            ## What's new in this build

            **New**
            - **Server — Updates itself.** Press [Update now](http://x) and it installs.

            **Fixed**
            - **Web — Backups.** They show progress.

            Full list: [what's new](https://example.com).
            """;

        var lines = KhyloReleaseFeed.WhatsNew(Body).Split((char)10);

        Assert.Equal(["New", "- Server — Updates itself. Press Update now and it installs.", "Fixed", "- Web — Backups. They show progress."], lines);
    }

    [Fact]
    public void WhatsNew_WithoutThatPart_IsEmpty()
        => Assert.Equal(string.Empty, KhyloReleaseFeed.WhatsNew("Just some notes"));
}
