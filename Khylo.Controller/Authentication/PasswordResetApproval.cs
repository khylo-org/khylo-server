namespace Khylo.Controller.Authentication;

/// <summary>What typing a code did, and for which request.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Request">The request, when there was one.</param>
public sealed record PasswordResetApproval(PasswordResetApprovalOutcome Outcome, PasswordResetRequestInfo? Request);
