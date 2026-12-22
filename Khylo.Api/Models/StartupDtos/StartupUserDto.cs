namespace Khylo.Api.Models.StartupDtos;

/// <summary>
/// The startup user DTO.
/// </summary>
public class StartupUserDto
{
    /// <summary>
    /// Gets or sets the username.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the user's password.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the account already has a password, so setup shows it as done
    /// when someone goes back to that step (the password itself is never sent).
    /// </summary>
    public bool HasPassword { get; set; }
}
