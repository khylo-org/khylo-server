using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Khylo.Server.Implementations.Users;

/// <summary>
/// The one-time PIN that "Reset it on the server itself" writes into Khylo's data folder.
/// </summary>
public static class PasswordResetPin
{
    /// <summary>
    /// The start of every PIN file's name (the rest is a hash of the user name, then .json).
    /// </summary>
    public const string FilePrefix = "passwordreset";

    /// <summary>
    /// Whether a typed PIN is the saved one. People type it as they read it: with or without the dashes, in capitals
    /// or not, with spaces.
    /// </summary>
    /// <param name="saved">The PIN in the file.</param>
    /// <param name="typed">What the person typed.</param>
    /// <returns>True when they are the same PIN.</returns>
    public static bool Matches(string? saved, string? typed)
    {
        var expected = Normalize(saved);
        var actual = Normalize(typed);
        return expected.Length > 0
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual));
    }

    private static string Normalize(string? pin)
        => pin is null ? string.Empty : new string(pin.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}
