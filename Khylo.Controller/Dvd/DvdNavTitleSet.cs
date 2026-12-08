using System.Collections.Generic;

namespace Khylo.Controller.Dvd;

/// <summary>One title set (or the disc's own menus, as set 0) as the menu player needs it.</summary>
internal sealed class DvdNavTitleSet
{
    /// <summary>Gets the menus, by language.</summary>
    public IReadOnlyList<DvdMenuLanguage> Menus { get; init; } = [];

    /// <summary>Gets the titles' program chains.</summary>
    public IReadOnlyList<DvdProgramChain> Chains { get; init; } = [];

    /// <summary>Gets, for every title, the program chain and program each chapter starts at.</summary>
    public IReadOnlyList<IReadOnlyList<(int Chain, int Program)>> Chapters { get; init; } = [];

    /// <summary>Gets the menu video.</summary>
    public DvdFile? MenuVideo { get; init; }

    /// <summary>Gets the titles' video files, in playing order.</summary>
    public IReadOnlyList<DvdFile> TitleVideo { get; init; } = [];

    /// <summary>Gets a value indicating whether the menus are widescreen.</summary>
    public bool MenuIsWide { get; init; }

    /// <summary>Gets a value indicating whether the menus are PAL.</summary>
    public bool MenuIsPal { get; init; }

    /// <summary>Gets a value indicating whether the titles are widescreen.</summary>
    public bool TitleIsWide { get; init; }

    /// <summary>Gets a value indicating whether the titles are PAL.</summary>
    public bool TitleIsPal { get; init; }
}
