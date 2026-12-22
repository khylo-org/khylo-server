namespace Khylo.Controller.Dvd;

/// <summary>The places a disc's command can go. The first seventeen have the numbers the disc uses.</summary>
internal enum DvdLinkKind
{
    /// <summary>Nowhere.</summary>
    None = 0,

    /// <summary>The start of this cell.</summary>
    TopCell = 1,

    /// <summary>The next cell.</summary>
    NextCell = 2,

    /// <summary>The previous cell.</summary>
    PreviousCell = 3,

    /// <summary>The start of this program.</summary>
    TopProgram = 5,

    /// <summary>The next program.</summary>
    NextProgram = 6,

    /// <summary>The previous program.</summary>
    PreviousProgram = 7,

    /// <summary>The start of this chain.</summary>
    TopChain = 9,

    /// <summary>The next chain.</summary>
    NextChain = 10,

    /// <summary>The previous chain.</summary>
    PreviousChain = 11,

    /// <summary>The chain one level up.</summary>
    GoUpChain = 12,

    /// <summary>The commands after this chain.</summary>
    TailChain = 13,

    /// <summary>Back to the title a menu was opened from.</summary>
    Resume = 16,

    /// <summary>A chain by number.</summary>
    Chain,

    /// <summary>A chapter by number.</summary>
    Chapter,

    /// <summary>A program by number.</summary>
    Program,

    /// <summary>A cell by number.</summary>
    Cell,

    /// <summary>Stop playing.</summary>
    Exit,

    /// <summary>A title, counted over the whole disc.</summary>
    JumpTitle,

    /// <summary>A title of this title set.</summary>
    JumpSetTitle,

    /// <summary>A chapter of a title of this title set.</summary>
    JumpSetChapter,

    /// <summary>The disc's starting program.</summary>
    JumpFirstPlay,

    /// <summary>One of the disc's menus.</summary>
    JumpDiscMenu,

    /// <summary>A title set's menu.</summary>
    JumpSetMenu,

    /// <summary>A chain of the disc's menus.</summary>
    JumpDiscChain,

    /// <summary>The starting program, remembering the title.</summary>
    CallFirstPlay,

    /// <summary>One of the disc's menus, remembering the title.</summary>
    CallDiscMenu,

    /// <summary>A title set's menu, remembering the title.</summary>
    CallSetMenu,

    /// <summary>A chain of the disc's menus, remembering the title.</summary>
    CallDiscChain
}
