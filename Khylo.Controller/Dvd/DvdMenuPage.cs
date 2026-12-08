using System.Collections.Generic;

namespace Khylo.Controller.Dvd;

/// <summary>The buttons of a disc's own menu, from a moment in its video until the next page.</summary>
public sealed class DvdMenuPage
{
    /// <summary>Gets the moment in the video, in seconds.</summary>
    public double Seconds { get; init; }

    /// <summary>Gets the button to start on (0 to stay on the same one).</summary>
    public int Selected { get; init; }

    /// <summary>Gets the buttons.</summary>
    public IReadOnlyList<DvdMenuButton> Buttons { get; init; } = [];
}
