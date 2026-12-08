using System.Collections.Generic;

namespace Khylo.Controller.Dvd;

/// <summary>The buttons shown from a moment in a cell until the next page.</summary>
internal sealed class DvdButtonPage
{
    /// <summary>Gets the moment, in seconds from the start of the cell.</summary>
    public double Seconds { get; init; }

    /// <summary>Gets the sector the moment is at, counted from the start of the cell.</summary>
    public long Sector { get; init; }

    /// <summary>Gets the buttons (none when the disc takes them away).</summary>
    public IReadOnlyList<DvdButton> Buttons { get; init; } = [];

    /// <summary>Gets the button the disc selects (0 to keep the one before).</summary>
    public int Selected { get; init; }

    /// <summary>Gets the highlight colours: selected then pressed, for each of the three sets.</summary>
    public uint[] Colors { get; init; } = [];

    /// <summary>Gets or sets the picture the highlights are cut from, still packed: pages are remembered, and unpacked it's big.</summary>
    public byte[]? PackedPicture { get; set; }

    /// <summary>Unpacks the picture the highlights are cut from.</summary>
    /// <returns>The picture, or null when there is none.</returns>
    public DvdSubpicture? GetPicture() => PackedPicture is null ? null : DvdSubpicture.Decode(PackedPicture);
}
