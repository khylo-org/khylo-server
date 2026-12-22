using System;
using System.Globalization;

namespace Khylo.Controller.Dvd;

/// <summary>Where a cell is on a disc.</summary>
/// <param name="Domain">The domain.</param>
/// <param name="Set">The title set.</param>
/// <param name="Language">The menu language.</param>
/// <param name="Chain">The program chain, from 1.</param>
/// <param name="Cell">The cell, from 1.</param>
internal readonly record struct DvdCellRef(DvdDomain Domain, int Set, int Language, int Chain, int Cell)
{
    /// <summary>Reads the text form.</summary>
    /// <param name="text">The text.</param>
    /// <param name="cell">The cell.</param>
    /// <returns>False when it isn't one.</returns>
    public static bool TryParse(string? text, out DvdCellRef cell)
    {
        cell = default;
        var parts = (text ?? string.Empty).Split('-');
        if (parts.Length != 5)
        {
            return false;
        }

        Span<int> numbers = stackalloc int[5];
        for (var i = 0; i < 5; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]) || numbers[i] > 0xFFFF)
            {
                return false;
            }
        }

        if (numbers[0] is < (int)DvdDomain.DiscMenu or > (int)DvdDomain.Title)
        {
            return false;
        }

        cell = new DvdCellRef((DvdDomain)numbers[0], numbers[1], numbers[2], numbers[3], numbers[4]);
        return true;
    }

    /// <inheritdoc />
    public override string ToString()
        => string.Create(CultureInfo.InvariantCulture, $"{(int)Domain}-{Set}-{Language}-{Chain}-{Cell}");
}
