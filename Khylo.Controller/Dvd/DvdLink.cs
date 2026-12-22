namespace Khylo.Controller.Dvd;

/// <summary>Somewhere a disc's command wants to go.</summary>
/// <param name="Kind">The kind of link.</param>
/// <param name="First">Its first number.</param>
/// <param name="Second">Its second number.</param>
/// <param name="Third">Its third number.</param>
internal sealed record DvdLink(DvdLinkKind Kind, int First = 0, int Second = 0, int Third = 0);
