using System;
using System.IO;
using Khylo.Server.Core.Updates;
using Xunit;

namespace Khylo.Server.Implementations.Tests.Updates;

/// <summary>
/// Whether a Windows install can update itself from its Update page.
/// </summary>
public class WindowsUpdateTests
{
    [Fact]
    public void ALimitedAccount_WithTheInstallersHelper_CanUpdate()
    {
        // The default install: Khylo runs as LocalService and the system's helper installs for it
        var (can, why) = WindowsUpdate.Decide(realBuild: true, setUpByInstaller: true, privileged: false, helperInstalled: true);

        Assert.True(can);
        Assert.Null(why);
    }

    [Fact]
    public void ALimitedAccount_WithoutTheHelper_IsToldToRunTheInstallerOnce()
    {
        var (can, why) = WindowsUpdate.Decide(realBuild: true, setUpByInstaller: true, privileged: false, helperInstalled: false);

        Assert.False(can);
        Assert.Contains("installer", why, StringComparison.Ordinal);
    }

    [Fact]
    public void KhyloWithSystemRights_UpdatesWithoutTheHelper()
    {
        Assert.True(WindowsUpdate.Decide(realBuild: true, setUpByInstaller: true, privileged: true, helperInstalled: false).Can);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ADevelopmentCopy_OrOneNotSetUpByTheInstaller_DoesNotUpdateItself(bool realBuild, bool setUpByInstaller)
    {
        var (can, why) = WindowsUpdate.Decide(realBuild, setUpByInstaller, privileged: true, helperInstalled: true);

        Assert.False(can);
        Assert.NotNull(why);
    }

    [Fact]
    public void TheHandOverFolder_IsMadeAgain_AfterTheCacheCleanupRemovedIt()
    {
        // Khylo's cache cleanup deletes empty folders, so between updates the stage folder is usually gone
        var cache = Path.Combine(Path.GetTempPath(), "khylo-stage-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cache);
        try
        {
            Assert.False(Directory.Exists(UpdateHelper.StageFolder(cache)));

            var stage = UpdateHelper.PrepareStageFolder(cache);

            Assert.Equal(UpdateHelper.StageFolder(cache), stage);
            Assert.True(Directory.Exists(stage));
        }
        finally
        {
            Directory.Delete(cache, true);
        }
    }
}
