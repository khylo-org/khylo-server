using System;
using System.IO;
using System.Linq;
using Khylo.Server.Core.PasswordReset;
using Khylo.Server.Implementations.Users;
using Xunit;

namespace Khylo.Server.Implementations.Tests.PasswordReset;

/// <summary>
/// "Reset it on the server itself": reading the PIN from the data folder, and typing it back.
/// </summary>
public sealed class ResetPinViewerTests : IDisposable
{
    private static readonly DateTime _now = new(2026, 12, 2, 20, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "khylo-pin-test-" + Guid.NewGuid().ToString("N"));

    public ResetPinViewerTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private static string PinFile(string user, string pin, DateTime until)
        => $"{{\"ExpirationDate\":\"{until:yyyy-MM-ddTHH:mm:ss.fffZ}\",\"PinFile\":\"x\",\"Pin\":\"{pin}\",\"UserName\":\"{user}\"}}";

    [Fact]
    public void AWaitingPin_IsShownWithWhoItIsFor()
    {
        var text = ResetPinViewer.Describe([PinFile("mom", "0A-1B-2C-3D", _now.AddMinutes(20))], _now, TimeZoneInfo.Utc);

        Assert.Contains("mom:  PIN 0A-1B-2C-3D", text, StringComparison.Ordinal);
        Assert.Contains("works until", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ExpiredPinsAndOtherFiles_AreLeftOut()
    {
        var text = ResetPinViewer.Describe(
            [PinFile("dad", "99-88-77-66", _now.AddMinutes(-1)), "not json", "{\"Something\":1}", PinFile("mom", "0A-1B-2C-3D", _now.AddMinutes(5))],
            _now,
            TimeZoneInfo.Utc);

        Assert.Contains("mom", text, StringComparison.Ordinal);
        Assert.DoesNotContain("dad", text, StringComparison.Ordinal);
        Assert.DoesNotContain("99-88-77-66", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NothingWaiting_SaysHowToStartOne()
    {
        var text = ResetPinViewer.Describe([PinFile("dad", "99-88-77-66", _now.AddMinutes(-1))], _now, TimeZoneInfo.Utc);

        Assert.StartsWith("No password reset is waiting.", text, StringComparison.Ordinal);
        Assert.Contains("Reset it on the server itself", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadWaiting_ReadsOnlyThePinFiles()
    {
        File.WriteAllText(Path.Combine(_folder, PasswordResetPin.FilePrefix + "abc.json"), PinFile("mom", "0A-1B-2C-3D", _now));
        File.WriteAllText(Path.Combine(_folder, "system.xml"), "<x/>");
        File.WriteAllText(Path.Combine(_folder, PasswordResetPin.FilePrefix + "notes.txt"), "x");

        var files = ResetPinViewer.ReadWaiting(_folder);

        Assert.Single(files);
        Assert.Contains("0A-1B-2C-3D", files.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void JoinArguments_KeepsEachArgumentWhole_ForTheAdministratorWindow()
    {
        Assert.Equal(
            "--show-reset-pin --datadir C:\\ProgramData\\Khylo\\data",
            ResetPinViewer.JoinArguments(["--show-reset-pin", "--datadir", "C:\\ProgramData\\Khylo\\data"]));
        Assert.Equal(
            "--datadir \"D:\\Khylo Data\\data\\\\\"",
            ResetPinViewer.JoinArguments(["--datadir", "D:\\Khylo Data\\data\\"]));
        Assert.Equal("\"say \\\"hi\\\"\" \"\"", ResetPinViewer.JoinArguments(["say \"hi\"", string.Empty]));
    }

    [Theory]
    [InlineData("0A-1B-2C-3D", "0A-1B-2C-3D")]
    [InlineData("0A-1B-2C-3D", "0a1b2c3d")]
    [InlineData("0A-1B-2C-3D", " 0a 1b 2c 3d ")]
    public void APin_MatchesHoweverItIsTyped(string saved, string typed)
    {
        Assert.True(PasswordResetPin.Matches(saved, typed));
    }

    [Theory]
    [InlineData("0A-1B-2C-3D", "0A-1B-2C-3E")]
    [InlineData("0A-1B-2C-3D", "0A-1B-2C")]
    [InlineData("0A-1B-2C-3D", "")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void AWrongOrEmptyPin_DoesNotMatch(string? saved, string? typed)
    {
        Assert.False(PasswordResetPin.Matches(saved, typed));
    }
}
