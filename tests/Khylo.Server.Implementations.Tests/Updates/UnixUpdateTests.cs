using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Khylo.Server.Core.Updates;
using Xunit;

namespace Khylo.Server.Implementations.Tests.Updates;

/// <summary>
/// Linux (the .deb, the .tar.gz, the Proxmox container) and Mac self-updates: which file, when it's allowed, and the script root runs.
/// </summary>
public sealed class UnixUpdateTests : IDisposable
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "khylo-unix-update-tests-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("Deb", Architecture.X64, "khylo-server_26.11.30.01_amd64.deb")]
    [InlineData("Deb", Architecture.Arm64, "khylo-server_26.11.30.01_arm64.deb")]
    [InlineData("Tarball", Architecture.X64, "khylo-server-26.11.30.01-linux-amd64.tar.gz")]
    [InlineData("Tarball", Architecture.Arm64, "khylo-server-26.11.30.01-linux-arm64.tar.gz")]
    [InlineData("Mac", Architecture.X64, "khylo-server-26.11.30.01-macos-x64.tar.gz")]
    [InlineData("Mac", Architecture.Arm64, "khylo-server-26.11.30.01-macos-arm64.tar.gz")]
    public void EachKindOfInstall_UpdatesFromTheFileItWasInstalledFrom(string kind, Architecture architecture, string expected)
    {
        // The names the release page actually has (Servers/Linux and Servers/Mac build them)
        Assert.Equal(expected, UnixUpdate.AssetName(Enum.Parse<UnixUpdate.Kind>(kind), "26.11.30.01", architecture));
    }

    [Fact]
    public void AnInstallThatDoesntUpdateItself_HasNoFile()
    {
        Assert.Throws<InvalidOperationException>(() => UnixUpdate.AssetName(UnixUpdate.Kind.None, "26.11.30.01", Architecture.X64));
    }

    [Fact]
    public void Docker_IsToldToPull_WhateverElseIsTrue()
    {
        var (can, why) = UnixUpdate.Decide(docker: true, realBuild: true, UnixUpdate.Kind.Deb, helperInstalled: true);

        Assert.False(can);
        Assert.Contains("docker compose pull", why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Deb")]
    [InlineData("Tarball")]
    [InlineData("Mac")]
    public void AnInstallWithTheHelper_UpdatesItself(string kind)
    {
        var (can, why) = UnixUpdate.Decide(docker: false, realBuild: true, Enum.Parse<UnixUpdate.Kind>(kind), helperInstalled: true);

        Assert.True(can);
        Assert.Null(why);
    }

    [Fact]
    public void AnInstallFromBeforeTheHelper_IsToldToInstallOnceByHand()
    {
        var (can, why) = UnixUpdate.Decide(docker: false, realBuild: true, UnixUpdate.Kind.Deb, helperInstalled: false);

        Assert.False(can);
        Assert.Contains("once", why, StringComparison.Ordinal);
    }

    [Fact]
    public void ADevelopmentCopy_DoesntUpdateItself()
    {
        Assert.False(UnixUpdate.Decide(docker: false, realBuild: false, UnixUpdate.Kind.Deb, helperInstalled: true).Can);
    }

    [Fact]
    public void TheHelper_ChecksAPackageByItsOwnName()
    {
        var stage = UpdateHelper.PrepareStageFolder(Path.Combine(_root, "cache"));
        var work = Path.Combine(_root, "work");
        Directory.CreateDirectory(work);
        using var khylo = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var package = RandomNumberGenerator.GetBytes(2048);
        const string Name = "khylo-server_26.11.30.01_amd64.deb";
        File.WriteAllBytes(Path.Combine(stage, Name), package);
        var sums = Encoding.UTF8.GetBytes($"{Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant()}  {Name}\n");
        UpdateHelper.HandOver(stage, sums, khylo.SignData(sums, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence), "DEV-V26.11.30.01", 8096);

        var plan = UpdateHelper.Verify(
            stage,
            work,
            "DEV-V26.11.25.03",
            version => UnixUpdate.AssetName(UnixUpdate.Kind.Deb, version, Architecture.X64),
            khylo.ExportSubjectPublicKeyInfoPem());

        Assert.Equal(Name, plan.FileName);
        Assert.Equal(package, File.ReadAllBytes(plan.SetupPath));
    }

    [Fact]
    public void ADebUpdate_IsInstalledWithApt_KeepingTheOwnersSettings()
    {
        var script = UnixUpdate.Script(UnixUpdate.Kind.Deb, "/var/lib/khylo-update/run-1", "/var/lib/khylo-update/run-1/khylo-server_26.11.30.01_amd64.deb", Sha, "DEV-V26.11.30.01", 8096, null);

        Assert.StartsWith("#!/bin/sh\n", script, StringComparison.Ordinal);
        Assert.Contains("KIND='deb'", script, StringComparison.Ordinal);
        Assert.Contains("apt-get install -y", script, StringComparison.Ordinal);
        Assert.Contains("--force-confold", script, StringComparison.Ordinal);
        Assert.Contains("BUILD='DEV-V26.11.30.01'", script, StringComparison.Ordinal);
        Assert.Contains("rolledback|$BUILD", script, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ATarballUpdate_RunsTheDownloadsInstallScript()
    {
        var script = UnixUpdate.Script(UnixUpdate.Kind.Tarball, "/var/lib/khylo-update/run-1", "/var/lib/khylo-update/run-1/khylo-server-26.11.30.01-linux-amd64.tar.gz", Sha, "DEV-V26.11.30.01", 8096, null);

        Assert.Contains("KIND='tarball'", script, StringComparison.Ordinal);
        Assert.Contains("install.sh", script, StringComparison.Ordinal);
    }

    [Fact]
    public void AMacUpdate_RunsInstallScriptForTheAccountKhyloRunsAs()
    {
        var script = UnixUpdate.Script(UnixUpdate.Kind.Mac, "/Library/Application Support/KhyloUpdate/run-1", "/Library/Application Support/KhyloUpdate/run-1/khylo-server-26.11.30.01-macos-arm64.tar.gz", Sha, "DEV-V26.11.30.01", 8096, "dan");

        Assert.StartsWith("#!/bin/bash\n", script, StringComparison.Ordinal);
        Assert.Contains("OWNER='dan'", script, StringComparison.Ordinal);
        Assert.Contains("SUDO_USER=\"$OWNER\"", script, StringComparison.Ordinal);
        Assert.Contains("WORK='/Library/Application Support/KhyloUpdate/run-1'", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DEV-V26.11.30.01", Sha, 8096, "/var/lib/khylo-update/it's", null)]
    [InlineData("26.11.30.01; rm -rf /", Sha, 8096, "/var/lib/khylo-update/run-1", null)]
    [InlineData("DEV-V26.11.30.01", "not-a-checksum", 8096, "/var/lib/khylo-update/run-1", null)]
    [InlineData("DEV-V26.11.30.01", Sha, 0, "/var/lib/khylo-update/run-1", null)]
    [InlineData("DEV-V26.11.30.01", Sha, 8096, "relative/run-1", null)]
    public void NothingUnchecked_GoesIntoTheScript(string build, string sha, int port, string work, string? owner)
    {
        Assert.Throws<InvalidOperationException>(() => UnixUpdate.Script(UnixUpdate.Kind.Deb, work, work + "/khylo.deb", sha, build, port, owner));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("root")]
    [InlineData("dan'; reboot; '")]
    [InlineData("")]
    public void AMacUpdate_NeedsAPlainAccountName(string? owner)
    {
        Assert.Throws<InvalidOperationException>(() => UnixUpdate.Script(UnixUpdate.Kind.Mac, "/x/run-1", "/x/run-1/k.tar.gz", Sha, "DEV-V26.11.30.01", 8096, owner == "root" ? UnixUpdate.MacOwner("<key>UserName</key><string>root</string>") : owner));
    }

    [Fact]
    public void TheMacOwner_IsReadFromKhylosLaunchdFile()
    {
        const string Plist = "<dict>\n\t<key>Label</key><string>org.khylo.server</string>\n\t<key>UserName</key><string>dan.s</string>\n</dict>";

        Assert.Equal("dan.s", UnixUpdate.MacOwner(Plist));
        Assert.Null(UnixUpdate.MacOwner("<key>UserName</key><string>root</string>"));
        Assert.Null(UnixUpdate.MacOwner("<key>UserName</key><string>a b</string>"));
        Assert.Null(UnixUpdate.MacOwner("<dict></dict>"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }
        catch (IOException)
        {
            // A temporary folder that could not be removed is not a failed test
        }
    }
}
