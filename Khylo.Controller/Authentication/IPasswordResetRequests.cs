using System;
using System.Collections.Generic;

namespace Khylo.Controller.Authentication;

/// <summary>
/// "Forgot password" by approval (see Docs/SIGN_IN.md): the sign-in page asks for a reset and shows a code; the person, on a
/// device that is still signed in as them, or an administrator types that code to approve it; the sign-in page then sets a new
/// password. Requests live in memory only, so a restart cancels them.
/// </summary>
public interface IPasswordResetRequests
{
    /// <summary>
    /// Starts a request. One for an account that can't be reset this way (unknown, disabled, or remote access off from outside
    /// the home) is made just the same but can never be approved, so the answer never tells whether a name exists.
    /// </summary>
    /// <param name="userId">The account, or null for a request that can never be approved.</param>
    /// <param name="userName">The account's name (or the name that was typed).</param>
    /// <param name="fromDevice">The device or app the request came from, for the administrators' list.</param>
    /// <param name="fromAddress">The address the request came from.</param>
    /// <returns>The code and secret, or null when this address has asked too often.</returns>
    PasswordResetStart? Start(Guid? userId, string userName, string fromDevice, string fromAddress);

    /// <summary>
    /// Where a request stands, for the sign-in page that is waiting on it.
    /// </summary>
    /// <param name="secret">The request's secret.</param>
    /// <returns>The stage.</returns>
    PasswordResetStage StageOf(string secret);

    /// <summary>
    /// Approves a request by the code the requester read out.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <param name="approverId">Who is approving.</param>
    /// <param name="approverIsAdministrator">Whether they may approve someone else's request.</param>
    /// <param name="approverName">Their name, for the activity log.</param>
    /// <returns>What happened, and for whom.</returns>
    PasswordResetApproval Approve(string code, Guid approverId, bool approverIsAdministrator, string approverName);

    /// <summary>
    /// The approved request behind a secret, without using it up (so a password the rules turn down doesn't waste it).
    /// </summary>
    /// <param name="secret">The request's secret.</param>
    /// <returns>The request, or null when it isn't approved or has run out.</returns>
    PasswordResetRequestInfo? Approved(string secret);

    /// <summary>
    /// Uses an approved request up. Only one caller ever gets it.
    /// </summary>
    /// <param name="secret">The request's secret.</param>
    /// <returns>The request, or null when it isn't approved, has run out, or was already used.</returns>
    PasswordResetRequestInfo? Take(string secret);

    /// <summary>
    /// The requests waiting for approval, for administrators. Codes are never part of this.
    /// </summary>
    /// <returns>The waiting requests.</returns>
    IReadOnlyList<PasswordResetRequestInfo> Waiting();

    /// <summary>
    /// Turns a request down.
    /// </summary>
    /// <param name="id">The request's id.</param>
    /// <returns>Whether there was one.</returns>
    bool Deny(Guid id);

    /// <summary>
    /// Whether a code belongs to a request that is still open.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>True when it does.</returns>
    bool IsCodeInUse(string code);
}
