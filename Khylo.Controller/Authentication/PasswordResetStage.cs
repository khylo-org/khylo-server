namespace Khylo.Controller.Authentication;

/// <summary>Where a password reset request stands.</summary>
public enum PasswordResetStage
{
    /// <summary>Waiting for someone to type the code.</summary>
    Waiting,

    /// <summary>Approved: the new password can be set.</summary>
    Approved,

    /// <summary>Ran out, was turned down, was used, or never existed.</summary>
    Gone
}
