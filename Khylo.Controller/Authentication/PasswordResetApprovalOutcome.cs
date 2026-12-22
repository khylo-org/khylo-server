namespace Khylo.Controller.Authentication;

/// <summary>What typing a code did.</summary>
public enum PasswordResetApprovalOutcome
{
    /// <summary>Approved.</summary>
    Approved,

    /// <summary>No open request this person may approve has that code.</summary>
    NotFound,

    /// <summary>It was already approved.</summary>
    AlreadyApproved
}
