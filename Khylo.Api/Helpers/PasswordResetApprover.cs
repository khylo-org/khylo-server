using System.Globalization;
using System.Threading.Tasks;
using Khylo.Controller.Authentication;
using Khylo.Data;
using Khylo.Database.Implementations.Entities;
using Khylo.Model.Activity;

namespace Khylo.Api.Helpers;

/// <summary>
/// Approving a "Forgot password" request by its code (Docs/SIGN_IN.md, Forgot password), shared by the reset's own endpoint
/// and by Quick Connect's Authorize (which the iPhone's Add a Device uses). Wrong codes are counted like wrong passwords.
/// </summary>
public static class PasswordResetApprover
{
    /// <summary>
    /// Approves a request by code.
    /// </summary>
    /// <param name="requests">The waiting requests.</param>
    /// <param name="activity">The activity log.</param>
    /// <param name="code">The code that was typed.</param>
    /// <param name="approver">Who is approving.</param>
    /// <param name="mayApproveOthers">Whether they may approve someone else's request (an administrator in the dashboard).</param>
    /// <param name="remote">The address the approval came from.</param>
    /// <param name="approvedOn">The device or app it was approved on.</param>
    /// <returns>What happened, or null when there were too many wrong codes.</returns>
    public static async Task<PasswordResetApproval?> ApproveAsync(
        IPasswordResetRequests requests,
        IActivityManager activity,
        string code,
        User approver,
        bool mayApproveOthers,
        string remote,
        string approvedOn)
    {
        var key = "reset-approve:" + approver.Id.ToString("N", CultureInfo.InvariantCulture);
        if (LoginThrottle.RetryAfter(key, remote) is not null)
        {
            return null;
        }

        var outcome = requests.Approve(code, approver.Id, mayApproveOthers, approver.Username);
        if (outcome.Outcome == PasswordResetApprovalOutcome.NotFound)
        {
            LoginThrottle.RecordFailure(key, remote);
            return outcome;
        }

        LoginThrottle.RecordSuccess(key, remote);
        if (outcome.Outcome == PasswordResetApprovalOutcome.Approved)
        {
            await activity.CreateAsync(new ActivityLog(
                $"{approver.Username} approved a password reset for {outcome.Request!.UserName}",
                "PasswordResetApproved",
                approver.Id)
            {
                ShortOverview = $"Approved on {approvedOn}, IP address {remote}"
            }).ConfigureAwait(false);
        }

        return outcome;
    }
}
