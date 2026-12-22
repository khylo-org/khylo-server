namespace Khylo.Controller.Dvd;

/// <summary>Where on a DVD the player is.</summary>
internal enum DvdDomain
{
    /// <summary>The short program every disc starts with.</summary>
    FirstPlay = 0,

    /// <summary>The menus of the whole disc.</summary>
    DiscMenu = 1,

    /// <summary>The menus of one title set.</summary>
    SetMenu = 2,

    /// <summary>The titles: the film, episodes and extras.</summary>
    Title = 3
}
