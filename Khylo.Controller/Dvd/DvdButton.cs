namespace Khylo.Controller.Dvd;

/// <summary>A button in a disc's menu. Positions are pixels in the disc's picture (720 wide, 480 or 576 high).</summary>
/// <param name="Left">The left edge.</param>
/// <param name="Top">The top edge.</param>
/// <param name="Right">The right edge.</param>
/// <param name="Bottom">The bottom edge.</param>
/// <param name="Colors">Which of the highlight colours it uses (0 for none).</param>
/// <param name="AutoAction">Whether moving to it presses it.</param>
/// <param name="Up">The button above.</param>
/// <param name="Down">The button below.</param>
/// <param name="Before">The button to the left.</param>
/// <param name="After">The button to the right.</param>
/// <param name="Command">What pressing it does.</param>
internal sealed record DvdButton(int Left, int Top, int Right, int Bottom, int Colors, bool AutoAction, int Up, int Down, int Before, int After, ulong Command);
