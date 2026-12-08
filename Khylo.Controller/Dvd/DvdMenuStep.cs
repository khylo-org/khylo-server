using System.Collections.Generic;

namespace Khylo.Controller.Dvd;

/// <summary>What a disc's own menu shows or does next.</summary>
public sealed class DvdMenuStep
{
    /// <summary>Gets the player's memory. The app sends it back with the next button press.</summary>
    public string State { get; init; } = string.Empty;

    /// <summary>Gets what to play, when the menu starts the film or an extra. The rest is empty then.</summary>
    public DvdMenuPlay? Play { get; init; }

    /// <summary>Gets the name of the piece of menu video to show.</summary>
    public string? Cell { get; init; }

    /// <summary>Gets a value indicating whether the piece moves or has sound. If not, its picture is enough.</summary>
    public bool HasVideo { get; init; }

    /// <summary>Gets a value indicating whether the picture is widescreen (16:9) rather than 4:3.</summary>
    public bool IsWide { get; init; }

    /// <summary>Gets the length in seconds.</summary>
    public double Seconds { get; init; }

    /// <summary>Gets a value indicating whether the video starts over when it ends.</summary>
    public bool Loops { get; init; }

    /// <summary>Gets how long to hold the last picture before going on, in seconds (-1 for until a button is pressed).</summary>
    public int HoldSeconds { get; init; }

    /// <summary>Gets the piece of menu video that follows, so the app can fetch it early.</summary>
    public string? NextCell { get; init; }

    /// <summary>Gets the pages of buttons, in order.</summary>
    public IReadOnlyList<DvdMenuPage> Pages { get; init; } = [];
}
