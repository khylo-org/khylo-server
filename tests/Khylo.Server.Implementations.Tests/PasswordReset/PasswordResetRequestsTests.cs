using System;
using System.Linq;
using Khylo.Controller.Authentication;
using Khylo.Controller.QuickConnect;
using Khylo.Server.Core.PasswordReset;
using Moq;
using Xunit;

namespace Khylo.Server.Implementations.Tests.PasswordReset;

/// <summary>
/// "Forgot password" by approval (Docs/SIGN_IN.md): who may approve, decoys, how long things last, single use, and limits.
/// </summary>
public class PasswordResetRequestsTests
{
    private static readonly Guid _mom = Guid.NewGuid();
    private static readonly Guid _dad = Guid.NewGuid();
    private static readonly Guid _admin = Guid.NewGuid();

    private DateTime _now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ARequest_GetsASixCharacterCode_AndALongSecret()
    {
        var requests = Make();

        var start = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;

        Assert.Matches("^[A-Z0-9]{6}$", start.Code);
        Assert.Matches("^[0-9A-F]{64}$", start.Secret);
        Assert.Equal(_now.AddMinutes(10), start.ExpiresAt);
        Assert.Equal(PasswordResetStage.Waiting, requests.StageOf(start.Secret));
    }

    [Fact]
    public void TheirOwnSignedInDevice_ApprovesIt_AndItIsUsedOnce()
    {
        var requests = Make();
        var start = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;

        var approval = requests.Approve(start.Code.ToLowerInvariant(), _mom, false, "mom");

        Assert.Equal(PasswordResetApprovalOutcome.Approved, approval.Outcome);
        Assert.Equal(PasswordResetStage.Approved, requests.StageOf(start.Secret));
        Assert.Equal(_mom, requests.Approved(start.Secret)!.UserId);
        Assert.Equal(_mom, requests.Take(start.Secret)!.UserId);
        Assert.Null(requests.Take(start.Secret));
        Assert.Equal(PasswordResetStage.Gone, requests.StageOf(start.Secret));
    }

    [Fact]
    public void Codes_HaveNoLookAlikeLetters_AndOneTypedAnywayStillWorks()
    {
        var requests = Make();
        var start = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;
        for (var i = 0; !start.Code.Contains('0', StringComparison.Ordinal) && !start.Code.Contains('1', StringComparison.Ordinal); i++)
        {
            // A fresh address each time, so the limit on starts doesn't get in the way
            start = requests.Start(_mom, "mom", "Chrome", "10.0.1." + i)!;
        }

        Assert.DoesNotContain(start.Code, c => c is 'O' or 'I' or 'L');

        var typed = start.Code.Replace('0', 'o').Replace('1', 'i');
        Assert.Equal(PasswordResetApprovalOutcome.Approved, requests.Approve(typed, _mom, false, "mom").Outcome);
    }

    [Fact]
    public void SomeoneElse_WhoIsntAnAdministrator_CantApproveIt()
    {
        var requests = Make();
        var start = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;

        Assert.Equal(PasswordResetApprovalOutcome.NotFound, requests.Approve(start.Code, _dad, false, "dad").Outcome);
        Assert.Equal(PasswordResetStage.Waiting, requests.StageOf(start.Secret));
    }

    [Fact]
    public void AnAdministrator_ApprovesAnyonesRequest_AndIsNamed()
    {
        var requests = Make();
        var start = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;

        var approval = requests.Approve(start.Code, _admin, true, "dan");

        Assert.Equal(PasswordResetApprovalOutcome.Approved, approval.Outcome);
        Assert.Equal("dan", requests.Approved(start.Secret)!.ApprovedBy);
        Assert.Equal(PasswordResetApprovalOutcome.AlreadyApproved, requests.Approve(start.Code, _admin, true, "dan").Outcome);
    }

    [Fact]
    public void ARequestThatCanNeverBeApproved_LooksTheSame_ButNobodyCanApproveIt()
    {
        var requests = Make();
        var real = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;
        var decoy = requests.Start(null, "nobody", "Chrome", "10.0.0.6")!;

        Assert.Matches("^[A-Z0-9]{6}$", decoy.Code);
        Assert.Equal(real.Secret.Length, decoy.Secret.Length);
        Assert.Equal(PasswordResetStage.Waiting, requests.StageOf(decoy.Secret));
        Assert.Equal(PasswordResetApprovalOutcome.NotFound, requests.Approve(decoy.Code, _admin, true, "dan").Outcome);
        Assert.Null(requests.Take(decoy.Secret));
        Assert.DoesNotContain(requests.Waiting(), r => r.UserName == "nobody");
    }

    [Fact]
    public void ACode_RunsOutAfterTenMinutes()
    {
        var requests = Make();
        var start = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;

        _now = _now.AddMinutes(11);

        Assert.Equal(PasswordResetStage.Gone, requests.StageOf(start.Secret));
        Assert.Equal(PasswordResetApprovalOutcome.NotFound, requests.Approve(start.Code, _mom, false, "mom").Outcome);
    }

    [Fact]
    public void AnApproval_RunsOutIfNoPasswordIsChosenWithinTenMinutes()
    {
        var requests = Make();
        var start = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;
        _now = _now.AddMinutes(9);
        requests.Approve(start.Code, _mom, false, "mom");

        // The approval starts its own ten minutes
        _now = _now.AddMinutes(9);
        Assert.NotNull(requests.Approved(start.Secret));
        _now = _now.AddMinutes(2);
        Assert.Null(requests.Take(start.Secret));
    }

    [Fact]
    public void TheAdministratorsList_ShowsWaitingRequestsOnly_AndDenyRemovesOne()
    {
        var requests = Make();
        var mom = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;
        var dad = requests.Start(_dad, "dad", "Safari", "10.0.0.6")!;
        requests.Approve(dad.Code, _dad, false, "dad");

        var waiting = Assert.Single(requests.Waiting());
        Assert.Equal("mom", waiting.UserName);
        Assert.Equal("Chrome", waiting.FromDevice);
        Assert.Equal("10.0.0.5", waiting.FromAddress);

        Assert.True(requests.Deny(waiting.Id));
        Assert.Equal(PasswordResetStage.Gone, requests.StageOf(mom.Secret));
        Assert.False(requests.Deny(waiting.Id));
    }

    [Fact]
    public void AFourthRequestForAnAccount_ReplacesTheOldest()
    {
        var requests = Make();
        var first = requests.Start(_mom, "mom", "Chrome", "10.0.0.1")!;
        requests.Start(_mom, "mom", "Chrome", "10.0.0.2");
        requests.Start(_mom, "mom", "Chrome", "10.0.0.3");
        requests.Start(_mom, "mom", "Chrome", "10.0.0.4");

        Assert.Equal(3, requests.Waiting().Count);
        Assert.Equal(PasswordResetStage.Gone, requests.StageOf(first.Secret));
    }

    [Fact]
    public void OneAddress_CantAskMoreThanFiveTimesIn15Minutes()
    {
        var requests = Make();
        for (var i = 0; i < 5; i++)
        {
            Assert.NotNull(requests.Start(null, "name" + i, "Chrome", "203.0.113.9"));
        }

        Assert.Null(requests.Start(_mom, "mom", "Chrome", "203.0.113.9"));
        Assert.NotNull(requests.Start(_mom, "mom", "Chrome", "10.0.0.5"));

        _now = _now.AddMinutes(16);
        Assert.NotNull(requests.Start(_mom, "mom", "Chrome", "203.0.113.9"));
    }

    [Fact]
    public void ACode_IsNeverOneQuickConnectIsWaitingOn()
    {
        var quickConnect = new Mock<IQuickConnect>();
        var asked = 0;
        quickConnect.Setup(q => q.IsCodeInUse(It.IsAny<string>())).Returns(() => ++asked <= 3);
        var requests = new PasswordResetRequests(quickConnect.Object) { Now = () => _now };

        var start = requests.Start(_mom, "mom", "Chrome", "10.0.0.5")!;

        Assert.Equal(4, asked);
        Assert.True(requests.IsCodeInUse(start.Code));
        Assert.False(requests.IsCodeInUse("NOPE00"));
    }

    [Fact]
    public void AWrongOrMadeUpSecret_IsNoRequest()
    {
        var requests = Make();
        requests.Start(_mom, "mom", "Chrome", "10.0.0.5");

        Assert.Equal(PasswordResetStage.Gone, requests.StageOf(string.Empty));
        Assert.Equal(PasswordResetStage.Gone, requests.StageOf(new string('A', 64)));
        Assert.Null(requests.Take("not-a-secret"));
        Assert.DoesNotContain(requests.Waiting(), r => r.ApprovedBy is not null);
    }

    private PasswordResetRequests Make() => new() { Now = () => _now };
}
