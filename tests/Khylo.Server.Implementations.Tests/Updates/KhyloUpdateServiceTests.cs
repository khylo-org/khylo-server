using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using Khylo.Common.Configuration;
using Khylo.Controller.Configuration;
using Khylo.Controller.Session;
using Khylo.Model.Activity;
using Khylo.Server.Core.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Khylo.Server.Implementations.Tests.Updates;

public sealed class KhyloUpdateServiceTests : IDisposable
{
    private const string Note = "Khylo updated to DEV-V20.01.01.07.";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "khylo-update-tests-" + Guid.NewGuid().ToString("N"));

    public KhyloUpdateServiceTests()
    {
        Directory.CreateDirectory(_dir);
    }

    // The build this test run reports as the one running, read the way the service reads it
    private static string RunningBuild => typeof(KhyloUpdateService).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "KhyloBuild")?.Value ?? string.Empty;

    [Fact]
    public void Note_FromAnotherBuild_IsNotShown()
    {
        var service = ServiceWithSavedNote(DateTime.UtcNow, "DEV-V20.01.01.07");

        Assert.Null(service.GetStatus().LastResult);
    }

    // The reported case: a note saved by an older server, with no build recorded, kept showing for a day after later installs
    [Fact]
    public void Note_SavedWithoutABuild_IsNotShown()
    {
        var service = ServiceWithSavedNote(DateTime.UtcNow, null);

        Assert.Null(service.GetStatus().LastResult);
    }

    [Fact]
    public void Note_FromThisBuild_IsShown()
    {
        var service = ServiceWithSavedNote(DateTime.UtcNow, RunningBuild);

        Assert.Equal(Note, service.GetStatus().LastResult);
    }

    [Fact]
    public void Note_FromThisBuild_GoesAfterADay()
    {
        var service = ServiceWithSavedNote(DateTime.UtcNow.AddHours(-25), RunningBuild);

        Assert.Null(service.GetStatus().LastResult);
    }

    [Fact]
    public void Dismissing_RemovesTheNote()
    {
        var service = ServiceWithSavedNote(DateTime.UtcNow, RunningBuild);

        var status = service.DismissResult();

        Assert.Null(status.LastResult);
        Assert.Null(service.GetStatus().LastResult);
    }

    // The reported case (2026-12-16): the Windows app was published as its own newer build, and every server would have offered
    // it as an update it could not install
    [Fact]
    public async System.Threading.Tasks.Task Check_NewerReleaseWithoutThisServersDownload_IsNotTheLatest()
    {
        const string Newer = "DEV-V99.12.16.01";
        const string Older = "DEV-V98.12.09.02";
        var service = ServiceWithFeed(
            "[" + Release(Newer, "khylo-desktop-99.12.16.01-windows-x64-setup.exe", "SHA256SUMS.txt", "SHA256SUMS.txt.sig") + ","
                + Release(Older, ServerFile(Older), "SHA256SUMS.txt", "SHA256SUMS.txt.sig") + "]");

        var status = await service.CheckAsync(System.Threading.CancellationToken.None);

        Assert.Equal(Older, status.Latest?.Build);
    }

    [Fact]
    public async System.Threading.Tasks.Task Check_NoReleaseHasThisServersDownload_OffersNothing()
    {
        var service = ServiceWithFeed("[" + Release("DEV-V99.12.16.01", "khylo-desktop-99.12.16.01-windows-x64-setup.exe", "SHA256SUMS.txt", "SHA256SUMS.txt.sig") + "]");

        var status = await service.CheckAsync(System.Threading.CancellationToken.None);

        Assert.Null(status.Latest);
        Assert.False(status.UpdateAvailable);
    }

    [Fact]
    public async System.Threading.Tasks.Task Check_ReleaseWithThisServersDownload_IsTheLatest()
    {
        const string Newer = "DEV-V99.12.16.01";
        var service = ServiceWithFeed("[" + Release(Newer, ServerFile(Newer), "SHA256SUMS.txt", "SHA256SUMS.txt.sig") + "]");

        var status = await service.CheckAsync(System.Threading.CancellationToken.None);

        Assert.Equal(Newer, status.Latest?.Build);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
            // A temporary folder that could not be removed is not a failed test
        }
    }

    // This server's own download for a build, named the way this machine's server would look for it (Docker has no file of
    // its own, and any server file counts there)
    private static string ServerFile(string build)
        => KhyloUpdateService.OwnDownloadName(build) ?? "khylo-server-docker-" + build[5..] + "-amd64.tar";

    private static string Release(string tag, params string[] files)
        => "{ \"tag_name\": \"" + tag + "\", \"prerelease\": false, \"draft\": false, \"body\": \"\", \"html_url\": \"u\", \"assets\": ["
            + string.Join(",", files.Select(f => "{ \"name\": \"" + f + "\", \"browser_download_url\": \"https://github.com/khylo-org/khylo/releases/download/" + tag + "/" + f + "\" }"))
            + "] }";

    private KhyloUpdateService ServiceWithFeed(string feedJson)
    {
        File.WriteAllText(Path.Combine(_dir, "khylo_updates.json"), "{\"Channel\":\"dev\"}");

        var paths = new Mock<IApplicationPaths>();
        paths.SetupGet(p => p.ConfigurationDirectoryPath).Returns(_dir);
        paths.SetupGet(p => p.CachePath).Returns(_dir);

        var http = new Mock<IHttpClientFactory>();
        http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FeedHandler(feedJson)));

        return new KhyloUpdateService(
            NullLogger<KhyloUpdateService>.Instance,
            paths.Object,
            Mock.Of<IServerConfigurationManager>(),
            Mock.Of<ISessionManager>(),
            Mock.Of<IActivityManager>(),
            http.Object);
    }

    private KhyloUpdateService ServiceWithSavedNote(DateTime writtenAt, string? build)
    {
        var buildField = build is null ? string.Empty : $",\"LastResultBuild\":\"{build}\"";
        File.WriteAllText(
            Path.Combine(_dir, "khylo_updates.json"),
            $"{{\"Channel\":\"dev\",\"LastResult\":\"{Note}\",\"LastResultAt\":\"{writtenAt:O}\"{buildField}}}");

        var paths = new Mock<IApplicationPaths>();
        paths.SetupGet(p => p.ConfigurationDirectoryPath).Returns(_dir);
        paths.SetupGet(p => p.CachePath).Returns(_dir);

        return new KhyloUpdateService(
            NullLogger<KhyloUpdateService>.Instance,
            paths.Object,
            Mock.Of<IServerConfigurationManager>(),
            Mock.Of<ISessionManager>(),
            Mock.Of<IActivityManager>(),
            Mock.Of<IHttpClientFactory>());
    }

    // Answers every request with a release list, so no test goes near the internet
    private sealed class FeedHandler(string json) : HttpMessageHandler
    {
        protected override System.Threading.Tasks.Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            => System.Threading.Tasks.Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
    }
}
