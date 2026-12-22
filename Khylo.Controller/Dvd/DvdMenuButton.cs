namespace Khylo.Controller.Dvd;

/// <summary>A button in a disc's own menu, as an app shows it.</summary>
public sealed class DvdMenuButton
{
    /// <summary>Gets the button's number, from 1.</summary>
    public int Number { get; init; }

    /// <summary>Gets the left edge, as a share of the picture's width.</summary>
    public double X { get; init; }

    /// <summary>Gets the top edge, as a share of the picture's height.</summary>
    public double Y { get; init; }

    /// <summary>Gets the width, as a share of the picture's width.</summary>
    public double Width { get; init; }

    /// <summary>Gets the height, as a share of the picture's height.</summary>
    public double Height { get; init; }

    /// <summary>Gets the button above.</summary>
    public int Up { get; init; }

    /// <summary>Gets the button below.</summary>
    public int Down { get; init; }

    /// <summary>Gets the button to the left.</summary>
    public int Left { get; init; }

    /// <summary>Gets the button to the right.</summary>
    public int Right { get; init; }

    /// <summary>Gets a value indicating whether moving to the button presses it.</summary>
    public bool IsAutomatic { get; init; }

    /// <summary>Gets a value indicating whether the disc draws a highlight for it. If not, the app draws its own.</summary>
    public bool HasHighlight { get; init; }
}
