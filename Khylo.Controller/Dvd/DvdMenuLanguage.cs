using System.Collections.Generic;

namespace Khylo.Controller.Dvd;

/// <summary>A set of menus in one language.</summary>
internal sealed class DvdMenuLanguage
{
    /// <summary>Gets the two-letter language as the disc stores it.</summary>
    public int Language { get; init; }

    /// <summary>Gets the program chains.</summary>
    public IReadOnlyList<DvdProgramChain> Chains { get; init; } = [];
}
