using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Khylo.Controller.Dvd;

/// <summary>
/// Everything a disc's own menus are made of: the menu and title program chains with their commands, colours and
/// cells. Discs are untrusted files, so every count is capped and anything unreadable is left out.
/// </summary>
internal sealed class DvdNavigation
{
    private const int Sector = DvdDisc.Sector;
    private const int MaxChains = 20000;
    private const int MaxCachedCells = 400;

    private readonly ConcurrentDictionary<DvdCellRef, DvdCellContent> _content = new();
    private readonly Dictionary<int, DvdNavTitleSet> _sets = [];
    private int _chainsRead;

    private DvdNavigation()
    {
    }

    /// <summary>Gets the program the disc starts with.</summary>
    public DvdProgramChain? FirstPlay { get; private set; }

    /// <summary>Gets the title set and the number within it, for every title on the disc.</summary>
    public IReadOnlyList<(int Set, int Number)> Titles { get; private set; } = [];

    /// <summary>Gets the title sets. Set 0 is the disc itself.</summary>
    public IReadOnlyDictionary<int, DvdNavTitleSet> Sets => _sets;

    /// <summary>Gets the region to claim, as the disc's bit mask: the first one the disc allows.</summary>
    public int Region { get; private set; } = 1;

    /// <summary>Gets a value indicating whether the disc has any menu video.</summary>
    public bool HasMenus => _sets.Values.Any(s => s.MenuVideo is not null && s.Menus.Any(m => m.Chains.Any(c => c.Cells.Length > 0)));

    /// <summary>Reads a disc's navigation.</summary>
    /// <param name="files">The disc's files.</param>
    /// <param name="readIndex">Reads an index file by name, without its extension.</param>
    /// <returns>The navigation.</returns>
    public static DvdNavigation Read(IReadOnlyList<DvdFile> files, Func<string, byte[]?> readIndex)
    {
        var nav = new DvdNavigation();
        var vmg = readIndex("VIDEO_TS");
        if (vmg is null || vmg.Length < Sector)
        {
            return nav;
        }

        var prohibited = vmg[0x23];
        for (var i = 0; i < 8; i++)
        {
            if ((prohibited & (1 << i)) == 0)
            {
                nav.Region = 1 << i;
                break;
            }
        }

        var firstPlay = U32(vmg, 0x84);
        nav.FirstPlay = firstPlay == 0 ? null : Try(() => ReadChain(vmg, checked((int)firstPlay)));

        nav.Titles = Try(() =>
        {
            var table = Offset(vmg, 0xC4);
            return Enumerable.Range(0, Math.Min(U16(vmg, table), 99))
                .Select(i => ((int)vmg[table + 8 + (i * 12) + 6], (int)vmg[table + 8 + (i * 12) + 7]))
                .ToArray();
        }) ?? [];

        nav._sets[0] = new DvdNavTitleSet
        {
            Menus = nav.ReadMenus(vmg, 0xC8),
            MenuVideo = files.FirstOrDefault(f => f.Name == "VIDEO_TS.VOB"),
            MenuIsWide = IsWide(vmg[0x100]),
            MenuIsPal = IsPal(vmg[0x100])
        };

        foreach (var number in nav.Titles.Select(t => t.Set).Where(n => n is > 0 and < 100).Distinct().Order())
        {
            var set = Try(() => nav.ReadSet(files, number, readIndex));
            if (set is not null)
            {
                nav._sets[number] = set;
            }
        }

        return nav;
    }

    /// <summary>Gets the program chains a player in a domain can reach.</summary>
    /// <param name="domain">The domain.</param>
    /// <param name="set">The title set.</param>
    /// <param name="language">The menu language.</param>
    /// <returns>The chains.</returns>
    public IReadOnlyList<DvdProgramChain> GetChains(DvdDomain domain, int set, int language)
    {
        if (domain == DvdDomain.FirstPlay)
        {
            return FirstPlay is null ? [] : [FirstPlay];
        }

        if (!_sets.TryGetValue(domain == DvdDomain.DiscMenu ? 0 : set, out var found))
        {
            return [];
        }

        if (domain == DvdDomain.Title)
        {
            return found.Chains;
        }

        return (found.Menus.FirstOrDefault(m => m.Language == language) ?? (found.Menus.Count > 0 ? found.Menus[0] : null))?.Chains ?? [];
    }

    /// <summary>Finds a cell.</summary>
    /// <param name="cell">Where it is.</param>
    /// <returns>The program chain and the cell, or null when there is no such cell.</returns>
    public (DvdProgramChain Chain, DvdNavCell Cell)? FindCell(DvdCellRef cell)
    {
        var chains = GetChains(cell.Domain, cell.Set, cell.Language);
        if (cell.Chain < 1 || cell.Chain > chains.Count)
        {
            return null;
        }

        var chain = chains[cell.Chain - 1];
        return cell.Cell < 1 || cell.Cell > chain.Cells.Length ? null : (chain, chain.Cells[cell.Cell - 1]);
    }

    /// <summary>Gets the bytes of a cell, from one of its sectors on.</summary>
    /// <param name="cell">The cell.</param>
    /// <param name="skipSectors">Sectors to leave out at the start.</param>
    /// <returns>The pieces, in playing order.</returns>
    public IReadOnlyList<DvdSegment> GetSegments(DvdCellRef cell, long skipSectors = 0)
    {
        if (FindCell(cell) is not { } found || !_sets.TryGetValue(cell.Domain == DvdDomain.DiscMenu ? 0 : cell.Set, out var set))
        {
            return [];
        }

        IReadOnlyList<DvdFile> files = cell.Domain == DvdDomain.Title ? set.TitleVideo : set.MenuVideo is null ? [] : [set.MenuVideo];
        var first = found.Cell.FirstSector + skipSectors;
        var pieces = new List<DvdSegment>();
        long fileStart = 0;
        foreach (var file in files)
        {
            var sectors = file.Length / Sector;
            var from = Math.Max(first, fileStart);
            var to = Math.Min(found.Cell.LastSector, fileStart + sectors - 1);
            if (from <= to)
            {
                pieces.Add(new DvdSegment
                {
                    Path = file.PhysicalPath,
                    Start = file.Offset + ((from - fileStart) * Sector),
                    Length = (to - from + 1) * Sector,
                    Seconds = found.Cell.Seconds
                });
            }

            fileStart += sectors;
        }

        return pieces;
    }

    /// <summary>Whether a cell's picture is widescreen, and whether it is PAL.</summary>
    /// <param name="cell">The cell.</param>
    /// <returns>The picture's shape.</returns>
    public (bool IsWide, bool IsPal) GetPicture(DvdCellRef cell)
    {
        if (!_sets.TryGetValue(cell.Domain == DvdDomain.DiscMenu ? 0 : cell.Set, out var set))
        {
            return (false, false);
        }

        return cell.Domain == DvdDomain.Title ? (set.TitleIsWide, set.TitleIsPal) : (set.MenuIsWide, set.MenuIsPal);
    }

    /// <summary>Gets a cell's buttons and highlight pictures (read once, then remembered).</summary>
    /// <param name="cell">The cell.</param>
    /// <returns>What the cell holds.</returns>
    public DvdCellContent GetContent(DvdCellRef cell)
    {
        if (_content.TryGetValue(cell, out var content))
        {
            return content;
        }

        content = DvdCellReader.Read(this, cell);
        if (_content.Count >= MaxCachedCells)
        {
            _content.Clear();
        }

        _content[cell] = content;
        return content;
    }

    private static int U16(byte[] b, int o) => (b[o] << 8) | b[o + 1];

    private static long U32(byte[] b, int o) => ((long)U16(b, o) << 16) | (uint)U16(b, o + 2);

    private static int Offset(byte[] b, int o) => checked((int)(U32(b, o) * Sector));

    private static bool IsWide(byte video) => ((video >> 2) & 3) == 3;

    private static bool IsPal(byte video) => ((video >> 4) & 3) == 1;

    private static T? Try<T>(Func<T> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Turns one of a disc's colours into red, green and blue.</summary>
    /// <param name="ycrcb">The colour as the disc stores it.</param>
    /// <returns>The colour, as 0x00RRGGBB.</returns>
    internal static uint ToRgb(uint ycrcb)
    {
        var y = 1.164 * (((ycrcb >> 16) & 0xFF) - 16.0);
        var cr = ((ycrcb >> 8) & 0xFF) - 128.0;
        var cb = (ycrcb & 0xFF) - 128.0;
        static uint Clamp(double v) => (uint)Math.Clamp(Math.Round(v), 0, 255);
        return (Clamp(y + (1.596 * cr)) << 16) | (Clamp(y - (0.813 * cr) - (0.391 * cb)) << 8) | Clamp(y + (2.018 * cb));
    }

    private static DvdProgramChain ReadChain(byte[] b, int start)
    {
        var programs = new int[b[start + 2]];
        var cells = new DvdNavCell[b[start + 3]];
        var commandTable = U16(b, start + 0xE4);
        var programMap = U16(b, start + 0xE6);
        var cellTable = U16(b, start + 0xE8);

        for (var i = 0; i < programs.Length && programMap > 0; i++)
        {
            programs[i] = b[start + programMap + i];
        }

        for (var i = 0; i < cells.Length; i++)
        {
            var o = start + cellTable + (i * 24);
            cells[i] = new DvdNavCell
            {
                BlockMode = b[o] >> 6,
                BlockType = (b[o] >> 4) & 3,
                Still = b[o + 2],
                Command = b[o + 3],
                Seconds = DvdDisc.ReadTime(b, o + 4),
                FirstSector = U32(b, o + 8),
                LastSector = U32(b, o + 20)
            };
        }

        ulong[] pre = [];
        ulong[] post = [];
        ulong[] cell = [];
        if (commandTable > 0)
        {
            var at = start + commandTable;
            var o = at + 8;
            ulong[] Commands(int count)
            {
                // The format allows 128 in all
                var list = new ulong[Math.Min(count, 255)];
                for (var i = 0; i < list.Length; i++, o += 8)
                {
                    list[i] = ((ulong)U32(b, o) << 32) | (ulong)U32(b, o + 4);
                }

                return list;
            }

            pre = Commands(U16(b, at));
            post = Commands(U16(b, at + 2));
            cell = Commands(U16(b, at + 4));
        }

        var palette = new uint[16];
        for (var i = 0; i < 16; i++)
        {
            palette[i] = ToRgb((uint)U32(b, start + 0xA4 + (i * 4)));
        }

        return new DvdProgramChain
        {
            Programs = programs,
            Cells = cells,
            Pre = pre,
            Post = post,
            CellCommands = cell,
            Next = U16(b, start + 0x9C),
            Previous = U16(b, start + 0x9E),
            GoUp = U16(b, start + 0xA0),
            Still = b[start + 0xA3],
            Palette = palette,
            Subpicture = (uint)U32(b, start + 0x1C)
        };
    }

    private DvdNavTitleSet ReadSet(IReadOnlyList<DvdFile> files, int number, Func<string, byte[]?> readIndex)
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"VTS_{number:00}_");
        var ifo = readIndex(name + "0") ?? throw new InvalidOperationException("No title set index");
        var video = new List<DvdFile>();
        for (var part = 1; part <= 9; part++)
        {
            var partName = string.Create(CultureInfo.InvariantCulture, $"{name}{part}.VOB");
            var file = files.FirstOrDefault(f => f.Name == partName);
            if (file is null)
            {
                break;
            }

            video.Add(file);
        }

        var chains = new List<DvdProgramChain>();
        var chainTable = Offset(ifo, 0xCC);
        var chainCount = U16(ifo, chainTable);
        for (var i = 0; i < chainCount; i++)
        {
            chains.Add(ReadEntry(ifo, chainTable, chainTable + 8 + (i * 8)));
        }

        var chapters = new List<IReadOnlyList<(int Chain, int Program)>>();
        var chapterTable = Offset(ifo, 0xC8);
        var titleCount = Math.Min(U16(ifo, chapterTable), 99);
        var end = (int)Math.Min(U32(ifo, chapterTable + 4) + 1, ifo.Length - chapterTable);
        for (var t = 0; t < titleCount; t++)
        {
            var from = checked((int)U32(ifo, chapterTable + 8 + (t * 4)));
            var to = t + 1 < titleCount ? checked((int)U32(ifo, chapterTable + 8 + ((t + 1) * 4))) : end;
            var list = new List<(int Chain, int Program)>();
            for (var o = from; o + 4 <= to && list.Count < 999; o += 4)
            {
                list.Add((U16(ifo, chapterTable + o), U16(ifo, chapterTable + o + 2)));
            }

            chapters.Add(list);
        }

        return new DvdNavTitleSet
        {
            Menus = ReadMenus(ifo, 0xD0),
            Chains = chains,
            Chapters = chapters,
            MenuVideo = files.FirstOrDefault(f => f.Name == name + "0.VOB"),
            TitleVideo = video,
            MenuIsWide = IsWide(ifo[0x100]),
            MenuIsPal = IsPal(ifo[0x100]),
            TitleIsWide = IsWide(ifo[0x200]),
            TitleIsPal = IsPal(ifo[0x200])
        };
    }

    private List<DvdMenuLanguage> ReadMenus(byte[] ifo, int pointer)
    {
        var languages = new List<DvdMenuLanguage>();
        try
        {
            if (U32(ifo, pointer) == 0)
            {
                return languages;
            }

            var table = Offset(ifo, pointer);
            var count = Math.Min(U16(ifo, table), 99);
            for (var i = 0; i < count; i++)
            {
                var unit = checked(table + (int)U32(ifo, table + 8 + (i * 8) + 4));
                var chains = new List<DvdProgramChain>();
                var chainCount = U16(ifo, unit);
                for (var c = 0; c < chainCount; c++)
                {
                    chains.Add(ReadEntry(ifo, unit, unit + 8 + (c * 8)));
                }

                languages.Add(new DvdMenuLanguage { Language = U16(ifo, table + 8 + (i * 8)), Chains = chains });
            }
        }
        catch (Exception)
        {
            // Keep the languages that could be read
        }

        return languages;
    }

    // A chain that can't be read becomes an empty one, so the numbers of the others stay right
    private DvdProgramChain ReadEntry(byte[] ifo, int table, int entry)
    {
        if (++_chainsRead > MaxChains)
        {
            throw new InvalidOperationException("Too many program chains");
        }

        var id = ifo[entry];
        var chain = Try(() => ReadChain(ifo, checked(table + (int)U32(ifo, entry + 4)))) ?? new DvdProgramChain();
        chain.EntryId = id;
        return chain;
    }
}
