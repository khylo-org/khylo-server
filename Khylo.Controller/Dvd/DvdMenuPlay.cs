namespace Khylo.Controller.Dvd;

/// <summary>Something a disc's own menu wants to play: the film, an episode or an extra.</summary>
public sealed class DvdMenuPlay
{
    /// <summary>Gets the title's number on the disc.</summary>
    public int Title { get; init; }

    /// <summary>Gets a value indicating whether it's the main feature.</summary>
    public bool IsMain { get; init; }

    /// <summary>Gets where to start, in seconds.</summary>
    public double StartSeconds { get; init; }

    /// <summary>Gets the audio track chosen in the menu, as a place in the title's list, or null when none was chosen.</summary>
    public int? Audio { get; init; }

    /// <summary>Gets the subtitles chosen in the menu, as a place in the title's list: -1 for off, null when none were chosen.</summary>
    public int? Subtitle { get; init; }
}
