namespace Khylo.Controller.Dvd;

/// <summary>One cell (a stretch of video) of a program chain.</summary>
internal sealed class DvdNavCell
{
    /// <summary>Gets the block mode: 0 none, 1 first camera angle, 2 inside, 3 last.</summary>
    public int BlockMode { get; init; }

    /// <summary>Gets the block type: 1 for camera angles.</summary>
    public int BlockType { get; init; }

    /// <summary>Gets how long the last picture is held, in seconds (255 means until a button is pressed).</summary>
    public int Still { get; init; }

    /// <summary>Gets the number of the command to run when the cell ends (0 for none).</summary>
    public int Command { get; init; }

    /// <summary>Gets the playing time.</summary>
    public double Seconds { get; init; }

    /// <summary>Gets the first sector, counted from the start of the video.</summary>
    public long FirstSector { get; init; }

    /// <summary>Gets the last sector.</summary>
    public long LastSector { get; init; }
}
