using System.Collections.Generic;

namespace Khylo.Controller.Dvd;

/// <summary>What a cell of a menu holds besides its video.</summary>
internal sealed class DvdCellContent
{
    /// <summary>Gets the pages of buttons, in order.</summary>
    public IReadOnlyList<DvdButtonPage> Pages { get; init; } = [];

    /// <summary>Gets a value indicating whether the cell has buttons.</summary>
    public bool HasButtons => Pages.Count > 0;
}
