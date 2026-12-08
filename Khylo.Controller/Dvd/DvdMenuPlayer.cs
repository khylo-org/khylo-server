using System;
using System.Collections.Generic;
using System.Linq;

namespace Khylo.Controller.Dvd;

/// <summary>
/// Plays a disc's own menus. The server works out what the disc does; the app shows the video and the highlights, and
/// says which button was pressed. Nothing is remembered here between calls: the app carries the player's memory.
/// </summary>
public static class DvdMenuPlayer
{
    /// <summary>Titles shorter than this aren't offered as extras, so the menu shows them itself.</summary>
    public const double ShortestTitle = 60;

    // Discs are full of near-empty cells that only exist to run a command
    private const double ShortestCell = 0.7;
    private const int MaxCells = 4000;
    private const int MaxMenuCells = 60;

    /// <summary>Starts the disc and goes to its first menu, past warnings and logos.</summary>
    /// <param name="disc">The disc.</param>
    /// <param name="language">The two-letter language wanted.</param>
    /// <returns>The menu, or null when the disc has none that works.</returns>
    public static DvdMenuStep? Start(DvdDisc disc, string? language)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (!disc.HasMenus)
        {
            return null;
        }

        var machine = new DvdMachine(disc.Navigation, language);
        machine.Start();
        return Settle(disc, machine, true) ?? OpenMain(disc, machine, language);
    }

    /// <summary>Opens the disc's main menu.</summary>
    /// <param name="disc">The disc.</param>
    /// <param name="state">The player's memory.</param>
    /// <returns>The menu, or null when there is none.</returns>
    public static DvdMenuStep? Root(DvdDisc disc, string? state)
    {
        ArgumentNullException.ThrowIfNull(disc);
        var machine = DvdMachine.Restore(disc.Navigation, state);
        if (machine is null)
        {
            return null;
        }

        var step = OpenMain(disc, machine, null);
        if (step is not null && step.Cell != machine.Cell.ToString())
        {
            return step;
        }

        // Some discs go back to the menu last used, which is this one. Starting over gives the first menu.
        var fresh = new DvdMachine(disc.Navigation);
        fresh.Start();
        fresh.KeepChoices(machine);
        return Settle(disc, fresh, true) ?? step;
    }

    /// <summary>Goes on after the piece of video being shown.</summary>
    /// <param name="disc">The disc.</param>
    /// <param name="state">The player's memory.</param>
    /// <returns>What follows, or null when the disc stops.</returns>
    public static DvdMenuStep? Next(DvdDisc disc, string? state)
    {
        ArgumentNullException.ThrowIfNull(disc);
        var machine = DvdMachine.Restore(disc.Navigation, state);
        if (machine is null)
        {
            return null;
        }

        // After a film or an extra, the next stop is a menu
        var afterTitle = machine.Domain == DvdDomain.Title && !ShowsInMenu(disc, machine);
        machine.FinishCell();
        return Settle(disc, machine, afterTitle);
    }

    /// <summary>Presses a button.</summary>
    /// <param name="disc">The disc.</param>
    /// <param name="state">The player's memory.</param>
    /// <param name="page">The page of buttons, from 0.</param>
    /// <param name="button">The button, from 1.</param>
    /// <returns>What follows, or null when the disc stops.</returns>
    public static DvdMenuStep? Press(DvdDisc disc, string? state, int page, int button)
    {
        ArgumentNullException.ThrowIfNull(disc);
        var machine = DvdMachine.Restore(disc.Navigation, state);
        if (machine is null || FindPage(disc, machine.Cell, page) is not { } found || button < 1 || button > found.Buttons.Count)
        {
            return null;
        }

        return machine.Press(button, found.Buttons[button - 1].Command) ? Settle(disc, machine, false) : Show(disc, machine);
    }

    /// <summary>Draws the picture over a menu, with a button highlighted.</summary>
    /// <param name="disc">The disc.</param>
    /// <param name="cell">The piece of menu video.</param>
    /// <param name="page">The page of buttons, from 0.</param>
    /// <param name="button">The button, from 1 (0 for none).</param>
    /// <param name="pressed">Whether the button is being pressed.</param>
    /// <returns>A see-through PNG, or null when there is no such menu.</returns>
    public static byte[]? GetOverlay(DvdDisc disc, string? cell, int page, int button, bool pressed)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (!DvdCellRef.TryParse(cell, out var where) || disc.Navigation.FindCell(where) is not { } found || FindPage(disc, where, page) is not { } buttons)
        {
            return null;
        }

        return DvdOverlay.Draw(buttons, found.Chain.Palette, GetHeight(disc, where), button, pressed);
    }

    /// <summary>Gets what ffmpeg needs to show a piece of menu video.</summary>
    /// <param name="disc">The disc.</param>
    /// <param name="cell">The piece of menu video.</param>
    /// <param name="still">True for just its picture, taken where the buttons appear.</param>
    /// <returns>The bytes to read and the size to show them at, or null when there is no such piece.</returns>
    public static (IReadOnlyList<DvdSegment> Segments, int Width, int Height, double Seconds)? GetVideo(DvdDisc disc, string? cell, bool still)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (!DvdCellRef.TryParse(cell, out var where) || disc.Navigation.FindCell(where) is not { } found)
        {
            return null;
        }

        // The film itself isn't menu video
        if (where.Domain == DvdDomain.Title && found.Cell.Seconds >= ShortestTitle && !disc.Navigation.GetContent(where).HasButtons)
        {
            return null;
        }

        var skip = still ? disc.Navigation.GetContent(where).Pages.Select(p => p.Sector).FirstOrDefault() : 0;
        var segments = disc.Navigation.GetSegments(where, skip);
        var height = GetHeight(disc, where);
        var width = disc.Navigation.GetPicture(where).IsWide ? height * 16 / 9 : height * 4 / 3;
        return segments.Count == 0 ? null : (segments, width + (width & 1), height, found.Cell.Seconds);
    }

    private static int GetHeight(DvdDisc disc, DvdCellRef cell) => disc.Navigation.GetPicture(cell).IsPal ? 576 : 480;

    private static DvdButtonPage? FindPage(DvdDisc disc, DvdCellRef cell, int page)
    {
        var pages = disc.Navigation.GetContent(cell).Pages;
        return page >= 0 && page < pages.Count ? pages[page] : null;
    }

    // For discs whose start leads nowhere: the film's root menu, then the disc's title menu, then any root menu
    private static DvdMenuStep? OpenMain(DvdDisc disc, DvdMachine from, string? language)
    {
        var mainSet = disc.MainTitle?.TitleSet ?? 1;
        var menus = new List<(int Set, int Menu)> { (mainSet, 3), (0, 2) };
        menus.AddRange(disc.Navigation.Sets.Keys.Where(s => s > 0 && s != mainSet).Select(s => (s, 3)));
        foreach (var (set, menu) in menus)
        {
            // Keep what the disc remembers, or start clean if it never got going
            var machine = from.IsStopped ? new DvdMachine(disc.Navigation, language) : from.Clone();
            machine.OpenMenu(set, menu);
            if (Settle(disc, machine, true) is { } step)
            {
                return step;
            }
        }

        return null;
    }

    // Some titles are part of the menus: a few seconds of logo, or a "menu" the disc's maker built as a title
    private static bool ShowsInMenu(DvdDisc disc, DvdMachine machine)
    {
        var title = disc.Titles.FirstOrDefault(t => t.Number == machine.Title);
        if (title is null)
        {
            return true;
        }

        return title.Number != disc.MainTitle?.Number && (title.Seconds < ShortestTitle || disc.Navigation.GetContent(machine.Cell).HasButtons);
    }

    // Runs the disc until there's something to show. Skipping goes past everything that comes before a menu.
    private static DvdMenuStep? Settle(DvdDisc disc, DvdMachine machine, bool skip)
    {
        var menuCells = 0;
        for (var i = 0; i < MaxCells && !machine.IsStopped; i++)
        {
            if (disc.Navigation.FindCell(machine.Cell) is not { } found)
            {
                return null;
            }

            if (machine.Domain == DvdDomain.Title && !ShowsInMenu(disc, machine))
            {
                if (!skip)
                {
                    return new DvdMenuStep { State = machine.Save(), Play = GetPlay(disc, machine) };
                }
            }
            else
            {
                if (disc.Navigation.GetContent(machine.Cell).HasButtons)
                {
                    return Show(disc, machine);
                }

                var isEmpty = found.Cell.Seconds < ShortestCell && found.Cell.Still == 0;
                if (!isEmpty && (!skip || LeadsToButtons(disc, machine, found.Chain)))
                {
                    return Show(disc, machine);
                }

                // A disc that only ever runs in circles has no menu to find
                if (++menuCells > MaxMenuCells)
                {
                    return null;
                }
            }

            machine.FinishCell();
        }

        return null;
    }

    // The opening animation of a menu is worth showing; warnings and logos aren't
    private static bool LeadsToButtons(DvdDisc disc, DvdMachine machine, DvdProgramChain chain)
    {
        var cell = machine.Cell;
        return cell.Domain != DvdDomain.Title
            && Enumerable.Range(cell.Cell + 1, Math.Max(0, chain.Cells.Length - cell.Cell))
                .Take(4)
                .Any(n => disc.Navigation.GetContent(cell with { Cell = n }).HasButtons);
    }

    private static DvdMenuPlay GetPlay(DvdDisc disc, DvdMachine machine)
    {
        var title = disc.Titles.First(t => t.Number == machine.Title);
        var audio = title.Audio.ToList().FindIndex(a => a.Index == machine.Audio);
        int? subtitle = null;
        if ((machine.Subtitle & 0x40) != 0)
        {
            var found = title.Subtitles.ToList().FindIndex(s => s.Index == (machine.Subtitle & 0x3F));
            subtitle = found >= 0 ? found : null;
        }
        else if (machine.Subtitle != DvdMachine.NoSubtitle)
        {
            subtitle = -1;
        }

        return new DvdMenuPlay
        {
            Title = title.Number,
            IsMain = title.Number == disc.MainTitle?.Number,
            StartSeconds = title.CellStarts.GetValueOrDefault((machine.Cell.Chain, machine.Cell.Cell)),
            Audio = audio >= 0 ? audio : null,
            Subtitle = subtitle
        };
    }

    private static DvdMenuStep? Show(DvdDisc disc, DvdMachine machine)
    {
        var cell = machine.Cell;
        if (disc.Navigation.FindCell(cell) is not { } found)
        {
            return null;
        }

        var hold = found.Cell.Still;
        if (hold == 0 && cell.Cell == found.Chain.Cells.Length)
        {
            hold = found.Chain.Still;
        }

        // Look ahead, so a looping menu can loop without a gap and the next piece can be fetched early
        var state = machine.Save();
        string? next = null;
        var loops = false;
        if (hold != 255)
        {
            var ahead = machine.Clone();
            ahead.FinishCell();
            if (!ahead.IsStopped)
            {
                next = ahead.Domain == DvdDomain.Title ? null : ahead.Cell.ToString();
                loops = hold == 0 && ahead.Save() == state;
            }
        }

        var picture = disc.Navigation.GetPicture(cell);
        var height = (double)GetHeight(disc, cell);
        var pages = disc.Navigation.GetContent(cell).Pages;
        return new DvdMenuStep
        {
            State = state,
            Cell = cell.ToString(),
            HasVideo = found.Cell.Seconds >= ShortestCell,
            IsWide = picture.IsWide,
            Seconds = found.Cell.Seconds,
            Loops = loops,
            HoldSeconds = hold == 255 ? -1 : hold,
            NextCell = loops ? null : next,
            Pages = pages.Select((page, index) => new DvdMenuPage
            {
                Seconds = page.Seconds,
                Selected = GetSelected(page, index, machine.Button),
                Buttons = GetButtons(page, height)
            }).ToArray()
        };
    }

    private static DvdMenuButton[] GetButtons(DvdButtonPage page, double height)
    {
        var picture = page.GetPicture();
        return page.Buttons.Select((b, i) => new DvdMenuButton
        {
            Number = i + 1,
            X = b.Left / 720.0,
            Y = b.Top / height,
            Width = Math.Max(0, b.Right - b.Left + 1) / 720.0,
            Height = Math.Max(0, b.Bottom - b.Top + 1) / height,
            Up = b.Up,
            Down = b.Down,
            Left = b.Before,
            Right = b.After,
            IsAutomatic = b.AutoAction,
            HasHighlight = DvdOverlay.HasHighlight(page, picture, b)
        }).ToArray();
    }

    private static int GetSelected(DvdButtonPage page, int index, int button)
    {
        if (page.Selected > 0 || page.Buttons.Count == 0)
        {
            return page.Selected;
        }

        return index == 0 ? Math.Clamp(button, 1, page.Buttons.Count) : 0;
    }
}
