namespace Khylo.Controller.QuickConnect;

/// <summary>
/// The codes people read off one screen and type on another (Quick Connect and "Forgot password"). The letters O, I
/// and L are never used, because on a TV they look like 0 and 1, and one typed anyway is read as that digit.
/// </summary>
public static class TypedCode
{
    /// <summary>
    /// The characters a code is made of.
    /// </summary>
    public const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ0123456789";

    /// <summary>
    /// What someone typed, as the code would be written.
    /// </summary>
    /// <param name="code">The typed code.</param>
    /// <returns>The code in capitals, with look-alike letters turned into the digits.</returns>
    public static string Read(string? code)
        => (code ?? string.Empty).Trim().ToUpperInvariant()
            .Replace('O', '0')
            .Replace('I', '1')
            .Replace('L', '1');
}
