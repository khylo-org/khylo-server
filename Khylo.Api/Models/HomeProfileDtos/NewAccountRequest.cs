namespace Khylo.Api.Models.HomeProfileDtos;

/// <summary>
/// The account to make when the server's administrator account and the one used for watching are kept apart.
/// </summary>
public class NewAccountRequest
{
    /// <summary>
    /// Gets or sets the new account's name.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the new account's password.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets the caller's own password, asked for again when an existing administrator hands the server to a new account.
    /// </summary>
    public string? CurrentPassword { get; set; }
}
