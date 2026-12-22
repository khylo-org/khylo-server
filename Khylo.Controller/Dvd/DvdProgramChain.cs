namespace Khylo.Controller.Dvd;

/// <summary>A program chain: a list of cells, and the small programs run before and after them.</summary>
internal sealed class DvdProgramChain
{
    /// <summary>Gets or sets what the chain is the entry of (0x82 the disc's title menu, 0x83 a root menu, and so on).</summary>
    public int EntryId { get; set; }

    /// <summary>Gets the first cell of every program.</summary>
    public int[] Programs { get; init; } = [];

    /// <summary>Gets the cells.</summary>
    public DvdNavCell[] Cells { get; init; } = [];

    /// <summary>Gets the commands run before the first cell.</summary>
    public ulong[] Pre { get; init; } = [];

    /// <summary>Gets the commands run after the last cell.</summary>
    public ulong[] Post { get; init; } = [];

    /// <summary>Gets the commands cells can run when they end.</summary>
    public ulong[] CellCommands { get; init; } = [];

    /// <summary>Gets the next chain (0 for none).</summary>
    public int Next { get; init; }

    /// <summary>Gets the previous chain (0 for none).</summary>
    public int Previous { get; init; }

    /// <summary>Gets the chain one level up (0 for none).</summary>
    public int GoUp { get; init; }

    /// <summary>Gets how long the last picture is held after the last cell (255 means until a button is pressed).</summary>
    public int Still { get; init; }

    /// <summary>Gets the sixteen colours used by subtitles and highlights, as 0x00RRGGBB.</summary>
    public uint[] Palette { get; init; } = [];

    /// <summary>Gets which stream holds the first subtitle or highlight track, per screen shape.</summary>
    public uint Subpicture { get; init; }
}
