// The way commands are read and followed here comes from libdvdnav (src/vm), written again in C#:
//   Copyright (C) 2000, 2001 Martin Norbäck, Håkan Hjort
//   Copyright (C) 2001-2004 the dvdnav project
// libdvdnav is free software under the GNU General Public License, version 2 or (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Khylo.Controller.Dvd;

/// <summary>
/// The small computer every DVD player has: it runs the disc's own commands to decide what plays next. Commands come
/// from an untrusted file, so there's a limit on how many run before the machine gives up and stops.
/// </summary>
internal sealed class DvdMachine
{
    private const byte Version = 1;
    private const int MaxCommands = 100_000;
    private const int MaxLinks = 5_000;

    private readonly DvdNavigation _navigation;
    private readonly ushort[] _general = new ushort[16];
    private readonly ushort[] _system = new ushort[24];
    private readonly ushort[] _resumeSystem = new ushort[5];
    private int _resumeSet;
    private int _resumeChain;
    private int _resumeCell;
    private int _set;
    private int _chain;
    private int _program;
    private int _cell;
    private int _commandsRun;

    /// <summary>Initializes a new instance of the <see cref="DvdMachine"/> class, ready to start the disc.</summary>
    /// <param name="navigation">The disc's navigation.</param>
    /// <param name="language">The two-letter language wanted.</param>
    public DvdMachine(DvdNavigation navigation, string? language = null)
    {
        _navigation = navigation;
        var lang = language is { Length: 2 } && char.IsAsciiLetter(language[0]) && char.IsAsciiLetter(language[1]) ? language.ToLowerInvariant() : "en";
        var code = (ushort)((lang[0] << 8) | lang[1]);
        _system[0] = code; // Menu language
        _system[1] = 15; // Audio track: not chosen
        _system[2] = NoSubtitle;
        _system[3] = 1; // Camera angle
        _system[4] = 1;
        _system[5] = 1;
        _system[7] = 1;
        _system[8] = 1 << 10; // Selected button
        _system[12] = ('U' << 8) | 'S';
        _system[13] = 15; // Parental level: everything. Khylo has its own controls.
        _system[14] = 0x0C00; // A widescreen TV
        _system[15] = 0x7CFC; // Every kind of sound
        _system[16] = code;
        _system[18] = code;
        _system[20] = (ushort)navigation.Region;
    }

    /// <summary>Gets the value the subtitle register starts with: nothing chosen.</summary>
    public static ushort NoSubtitle => 62;

    /// <summary>Gets a value indicating whether the disc told the player to stop, or led nowhere.</summary>
    public bool IsStopped { get; private set; }

    /// <summary>Gets where the player is.</summary>
    public DvdDomain Domain { get; private set; }

    /// <summary>Gets the cell that should play.</summary>
    public DvdCellRef Cell => new(Domain, Domain == DvdDomain.DiscMenu ? 0 : _set, Domain == DvdDomain.Title ? 0 : _system[0], _chain, _cell);

    /// <summary>Gets the title being played, counted over the whole disc.</summary>
    public int Title => _system[4];

    /// <summary>Gets the audio track the disc chose (15 when it hasn't).</summary>
    public int Audio => _system[1];

    /// <summary>Gets the subtitle track the disc chose, as the disc stores it.</summary>
    public int Subtitle => _system[2];

    /// <summary>Gets or sets the selected button, from 1.</summary>
    public int Button
    {
        get => _system[8] >> 10;
        set => _system[8] = (ushort)(Math.Clamp(value, 0, 36) << 10);
    }

    private IReadOnlyList<DvdProgramChain> Chains => _navigation.GetChains(Domain, _set, _system[0]);

    private DvdProgramChain? Chain => _chain >= 1 && _chain <= Chains.Count ? Chains[_chain - 1] : null;

    /// <summary>Gets the machine back from its text form.</summary>
    /// <param name="navigation">The disc's navigation.</param>
    /// <param name="state">The text.</param>
    /// <returns>The machine, or null when the text doesn't fit this disc.</returns>
    public static DvdMachine? Restore(DvdNavigation navigation, string? state)
    {
        // The text comes from the app. It only holds numbers, and every one is checked against the disc before use.
        if (state is null || state.Length > 400)
        {
            return null;
        }

        try
        {
            using var reader = new BinaryReader(new MemoryStream(Convert.FromBase64String(state)));
            if (reader.ReadByte() != Version)
            {
                return null;
            }

            var machine = new DvdMachine(navigation) { Domain = (DvdDomain)reader.ReadByte() };
            machine._set = reader.ReadUInt16();
            machine._chain = reader.ReadUInt16();
            machine._cell = reader.ReadUInt16();
            machine._resumeSet = reader.ReadUInt16();
            machine._resumeChain = reader.ReadUInt16();
            machine._resumeCell = reader.ReadUInt16();
            foreach (var registers in new[] { machine._general, machine._system, machine._resumeSystem })
            {
                for (var i = 0; i < registers.Length; i++)
                {
                    registers[i] = reader.ReadUInt16();
                }
            }

            var known = machine.Domain is DvdDomain.DiscMenu or DvdDomain.SetMenu or DvdDomain.Title && machine.FindProgram();
            return known ? machine : null;
        }
        catch (Exception ex) when (ex is FormatException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Gets the machine as text, to carry on from later.</summary>
    /// <returns>The text.</returns>
    public string Save()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(Version);
            writer.Write((byte)Domain);
            foreach (var number in new[] { _set, _chain, _cell, _resumeSet, _resumeChain, _resumeCell })
            {
                writer.Write((ushort)number);
            }

            foreach (var register in _general.Concat(_system).Concat(_resumeSystem))
            {
                writer.Write(register);
            }
        }

        return Convert.ToBase64String(stream.ToArray());
    }

    /// <summary>Makes a copy that can run ahead.</summary>
    /// <returns>The copy.</returns>
    public DvdMachine Clone()
    {
        var copy = new DvdMachine(_navigation)
        {
            Domain = Domain,
            IsStopped = IsStopped,
            _set = _set,
            _chain = _chain,
            _program = _program,
            _cell = _cell,
            _resumeSet = _resumeSet,
            _resumeChain = _resumeChain,
            _resumeCell = _resumeCell
        };
        _general.CopyTo(copy._general, 0);
        _system.CopyTo(copy._system, 0);
        _resumeSystem.CopyTo(copy._resumeSystem, 0);
        return copy;
    }

    /// <summary>Takes over the language, sound, subtitles and camera angle chosen on another machine.</summary>
    /// <param name="other">The other machine.</param>
    public void KeepChoices(DvdMachine other)
    {
        Array.Copy(other._system, 0, _system, 0, 4);
    }

    /// <summary>Starts the disc.</summary>
    public void Start()
    {
        if (_navigation.FirstPlay is null)
        {
            // Without a starting program a player begins with the first title
            Follow(new DvdLink(DvdLinkKind.JumpTitle, 1));
            return;
        }

        Follow(new DvdLink(DvdLinkKind.JumpFirstPlay));
    }

    /// <summary>Goes to a menu.</summary>
    /// <param name="set">The title set (0 for the disc's own menu).</param>
    /// <param name="menu">The menu (2 title, 3 root, 4 subtitles, 5 audio, 7 chapters).</param>
    public void OpenMenu(int set, int menu)
    {
        IsStopped = false;
        if (set == 0)
        {
            Follow(new DvdLink(DvdLinkKind.JumpDiscMenu, menu));
            return;
        }

        Domain = DvdDomain.DiscMenu;
        Follow(new DvdLink(DvdLinkKind.JumpSetMenu, set, 1, menu));
    }

    /// <summary>Goes on after the current cell has played.</summary>
    public void FinishCell()
    {
        var chain = Chain;
        if (chain is null || _cell < 1 || _cell > chain.Cells.Length)
        {
            IsStopped = true;
            return;
        }

        Follow(AfterCell(chain));
    }

    /// <summary>Presses a button.</summary>
    /// <param name="button">The button's number.</param>
    /// <param name="command">The button's command.</param>
    /// <returns>False when the button leads nowhere and the menu should stay.</returns>
    public bool Press(int button, ulong command)
    {
        Button = button;
        _commandsRun = 0;
        var link = Run([command]);
        if (link is null)
        {
            return false;
        }

        Follow(link);
        return true;
    }

    private static bool Compare(int operation, int a, int b) => operation switch
    {
        1 => (a & b) != 0,
        2 => a == b,
        3 => a != b,
        4 => a >= b,
        5 => a > b,
        6 => a <= b,
        7 => a < b,
        _ => true
    };

    // Bits are numbered as in the DVD specification: 63 is the first one of the command
    private static int Bits(ulong command, int first, int count) => (int)((command >> (first - count + 1)) & ((1UL << count) - 1));

    private static DvdLink? ReadSubLink(ulong command)
    {
        var kind = Bits(command, 4, 5);
        return kind > 16 ? null : new DvdLink((DvdLinkKind)kind, Bits(command, 15, 6));
    }

    private static DvdLink? ReadLink(ulong command)
        => Bits(command, 51, 4) switch
        {
            1 => ReadSubLink(command),
            4 => new DvdLink(DvdLinkKind.Chain, Bits(command, 14, 15)),
            5 => new DvdLink(DvdLinkKind.Chapter, Bits(command, 9, 10), Bits(command, 15, 6)),
            6 => new DvdLink(DvdLinkKind.Program, Bits(command, 6, 7), Bits(command, 15, 6)),
            7 => new DvdLink(DvdLinkKind.Cell, Bits(command, 7, 8), Bits(command, 15, 6)),
            _ => null
        };

    private static DvdLink? ReadJump(ulong command)
    {
        var kind = Bits(command, 51, 4);
        var target = Bits(command, 23, 2);
        var menu = Bits(command, 19, 4);
        var byte4 = Bits(command, 31, 8);
        var title = Bits(command, 22, 7);
        var chain = Bits(command, 46, 15);
        return (kind, target) switch
        {
            (1, _) => new DvdLink(DvdLinkKind.Exit),
            (2, _) => new DvdLink(DvdLinkKind.JumpTitle, title),
            (3, _) => new DvdLink(DvdLinkKind.JumpSetTitle, title),
            (5, _) => new DvdLink(DvdLinkKind.JumpSetChapter, title, Bits(command, 41, 10)),
            (6, 0) => new DvdLink(DvdLinkKind.JumpFirstPlay),
            (6, 1) => new DvdLink(DvdLinkKind.JumpDiscMenu, menu),
            (6, 2) => new DvdLink(DvdLinkKind.JumpSetMenu, byte4, Bits(command, 39, 8), menu),
            (6, 3) => new DvdLink(DvdLinkKind.JumpDiscChain, chain),
            (8, 0) => new DvdLink(DvdLinkKind.CallFirstPlay, byte4),
            (8, 1) => new DvdLink(DvdLinkKind.CallDiscMenu, menu, byte4),
            (8, 2) => new DvdLink(DvdLinkKind.CallSetMenu, menu, byte4),
            (8, 3) => new DvdLink(DvdLinkKind.CallDiscChain, chain, byte4),
            _ => null
        };
    }

    private int Register(int number)
    {
        if ((number & 0x80) == 0)
        {
            return _general[number & 15];
        }

        number &= 0x1F;
        return number < _system.Length ? _system[number] : 0;
    }

    private int RegisterOrNumber(ulong command, bool isNumber, int first)
        => isNumber ? Bits(command, first, 16) : Register(Bits(command, first - 8, 8));

    // Runs commands in order until one leads somewhere else
    private DvdLink? Run(ulong[] commands)
    {
        var line = 0;
        while (line < commands.Length)
        {
            if (++_commandsRun > MaxCommands)
            {
                return new DvdLink(DvdLinkKind.Exit);
            }

            var command = commands[line];
            line++;
            if (Bits(command, 63, 3) == 0)
            {
                var kind = Bits(command, 51, 4);
                if (kind == 0 || !TestNumber(command, 39, 31))
                {
                    continue;
                }

                if (kind == 2)
                {
                    return null;
                }

                if (kind == 3)
                {
                    _system[13] = (ushort)Bits(command, 11, 4);
                }

                var target = Bits(command, 7, 8);
                line = target > 0 ? target - 1 : line;
                continue;
            }

            var link = RunOne(command);
            if (link?.Kind == DvdLinkKind.None)
            {
                // Leads nowhere, but can still move the highlight
                Highlight(link.First);
            }
            else if (link is not null)
            {
                return link;
            }
        }

        return null;
    }

    private bool TestNumber(ulong command, int register, int value)
    {
        var operation = Bits(command, 54, 3);
        return operation == 0 || Compare(operation, Register(Bits(command, register, 8)), RegisterOrNumber(command, Bits(command, 55, 1) != 0, value));
    }

    private bool TestRegisters(ulong command, int first, int second)
    {
        var operation = Bits(command, 54, 3);
        return operation == 0 || Compare(operation, Register(Bits(command, first, 8)), Register(Bits(command, second, 8)));
    }

    private DvdLink? RunOne(ulong command)
    {
        bool test;
        switch (Bits(command, 63, 3))
        {
            case 1:
                if (Bits(command, 60, 1) != 0)
                {
                    return TestRegisters(command, 15, 7) ? ReadJump(command) : null;
                }

                return TestNumber(command, 39, 31) ? ReadLink(command) : null;
            case 2:
                if (!TestRegisters(command, 15, 7))
                {
                    return null;
                }

                SetSystem(command);
                return ReadLink(command);
            case 3:
                if (!TestNumber(command, 47, 15))
                {
                    return null;
                }

                SetGeneral(command, Bits(command, 35, 4), Bits(command, 19, 4), 31);
                return ReadLink(command);
            case 4:
                SetGeneral(command, Bits(command, 51, 4), Bits(command, 35, 4), 47);
                var operation = Bits(command, 54, 3);
                test = operation == 0 || Compare(operation, _general[Bits(command, 51, 4)], RegisterOrNumber(command, Bits(command, 55, 1) != 0, 31));
                return test ? ReadSubLink(command) : null;
            case 5 or 6:
                test = Bits(command, 60, 1) != 0 ? TestRegisters(command, 31, 23) : TestNumber(command, 39, 31);
                if (test)
                {
                    SetGeneral(command, Bits(command, 51, 4), Bits(command, 35, 4), 47);
                }

                return test || Bits(command, 63, 3) == 6 ? ReadSubLink(command) : null;
            default:
                return null;
        }
    }

    private void SetSystem(ulong command)
    {
        var isNumber = Bits(command, 60, 1) != 0;
        switch (Bits(command, 59, 4))
        {
            case 1:
                // Audio track, subtitle track and camera angle
                for (var i = 1; i <= 3; i++)
                {
                    var first = 47 - (i * 8);
                    if (Bits(command, first, 1) != 0)
                    {
                        _system[i] = (ushort)(isNumber ? Bits(command, first - 1, 7) : _general[Bits(command, first - 4, 4)]);
                    }
                }

                break;
            case 2:
                _system[9] = (ushort)RegisterOrNumber(command, isNumber, 47);
                _system[10] = (ushort)Bits(command, 23, 8);
                break;
            case 3:
                // Counters aren't needed for menus, so a counter just keeps its starting value
                _general[Bits(command, 19, 4)] = (ushort)RegisterOrNumber(command, isNumber, 47);
                break;
            case 6:
                _system[8] = (ushort)RegisterOrNumber(command, isNumber, 31);
                break;
        }
    }

    private void SetGeneral(ulong command, int register, int other, int value)
    {
        var operation = Bits(command, 59, 4);
        if (operation is 0 or > 11)
        {
            return;
        }

        var a = (int)_general[register];
        var b = RegisterOrNumber(command, Bits(command, 60, 1) != 0, value);
        if (operation == 2)
        {
            _general[other] = (ushort)a;
        }

        _general[register] = (ushort)(operation switch
        {
            1 or 2 => b,
            3 => Math.Min(a + b, 0xFFFF),
            4 => Math.Max(a - b, 0),
            5 => (int)Math.Min((long)a * b, 0xFFFF),
            6 => b == 0 ? 0xFFFF : a / b,
            7 => b == 0 ? 0xFFFF : a % b,
#pragma warning disable CA5394 // A disc's shuffle, not a secret
            8 => b == 0 ? 0 : Random.Shared.Next(b) + 1,
#pragma warning restore CA5394
            9 => a & b,
            10 => a | b,
            _ => a ^ b
        });
    }

    // Follows links until there's a cell to play
    private void Follow(DvdLink? link)
    {
        _commandsRun = 0;
        for (var i = 0; i < MaxLinks; i++)
        {
            if (link is null)
            {
                return;
            }

            if (link.Kind == DvdLinkKind.Exit)
            {
                break;
            }

            link = Step(link);
        }

        IsStopped = true;
    }

    private DvdLink? Step(DvdLink link)
    {
        var chain = Chain;
        switch (link.Kind)
        {
            case DvdLinkKind.TopCell:
                Highlight(link.First);
                return PlayCell();
            case DvdLinkKind.NextCell:
                Highlight(link.First);
                _cell++;
                return PlayCell();
            case DvdLinkKind.PreviousCell:
                Highlight(link.First);
                _cell = Math.Max(1, _cell - 1);
                return PlayCell();
            case DvdLinkKind.TopProgram:
                Highlight(link.First);
                return PlayProgram();
            case DvdLinkKind.NextProgram:
                Highlight(link.First);
                _program++;
                return PlayProgram();
            case DvdLinkKind.PreviousProgram:
                Highlight(link.First);
                _program = Math.Max(1, _program - 1);
                return PlayProgram();
            case DvdLinkKind.TopChain:
                Highlight(link.First);
                return PlayChain();
            case DvdLinkKind.NextChain:
                Highlight(link.First);
                return PlayChain(chain?.Next ?? 0);
            case DvdLinkKind.PreviousChain:
                Highlight(link.First);
                return PlayChain(chain?.Previous ?? 0);
            case DvdLinkKind.GoUpChain:
                Highlight(link.First);
                return PlayChain(chain?.GoUp ?? 0);
            case DvdLinkKind.TailChain:
                Highlight(link.First);
                return AfterChain();
            case DvdLinkKind.Resume:
                return Resume(link.First);
            case DvdLinkKind.Chain:
                return PlayChain(link.First);
            case DvdLinkKind.Chapter:
                Highlight(link.Second);
                return Domain == DvdDomain.Title && SetChapter(_system[5], link.First) ? PlayProgram() : Stop();
            case DvdLinkKind.Program:
                Highlight(link.Second);
                _program = link.First;
                return PlayProgram();
            case DvdLinkKind.Cell:
                Highlight(link.Second);
                _cell = link.First;
                return PlayCell();
            case DvdLinkKind.JumpTitle:
                return link.First >= 1 && link.First <= _navigation.Titles.Count ? JumpTitle(link.First) : Stop();
            case DvdLinkKind.JumpSetTitle:
                return JumpSetTitle(link.First);
            case DvdLinkKind.JumpSetChapter:
                Domain = DvdDomain.Title;
                return SetChapter(link.First, link.Second) ? PlayChainFromProgram() : Stop();
            case DvdLinkKind.CallFirstPlay or DvdLinkKind.CallDiscMenu or DvdLinkKind.CallSetMenu or DvdLinkKind.CallDiscChain:
                Remember(link.Kind == DvdLinkKind.CallFirstPlay ? link.First : link.Second);
                return EnterMenus(link.Kind, link.First);
            case DvdLinkKind.JumpSetMenu:
                return JumpSetMenu(link);
            default:
                return EnterMenus(link.Kind, link.First);
        }
    }

    private static DvdLink Stop() => new(DvdLinkKind.Exit);

    private void Highlight(int button)
    {
        if (button > 0)
        {
            Button = button;
        }
    }

    private DvdLink? EnterMenus(DvdLinkKind kind, int target)
    {
        switch (kind)
        {
            case DvdLinkKind.JumpFirstPlay or DvdLinkKind.CallFirstPlay:
                Domain = DvdDomain.FirstPlay;
                return PlayChain(1);
            case DvdLinkKind.CallSetMenu:
                Domain = DvdDomain.SetMenu;
                return PlayChain(FindMenu(target));
            case DvdLinkKind.JumpDiscMenu or DvdLinkKind.CallDiscMenu:
                Domain = DvdDomain.DiscMenu;
                return PlayChain(FindMenu(target));
            default:
                Domain = DvdDomain.DiscMenu;
                return PlayChain(target);
        }
    }

    private DvdLink? JumpSetMenu(DvdLink link)
    {
        if (link.First > 0)
        {
            _set = link.First;
            _system[5] = (ushort)link.Second;
            _system[4] = (ushort)FindTitle(_set, link.Second);
        }

        Domain = DvdDomain.SetMenu;
        return PlayChain(FindMenu(link.Third));
    }

    private DvdLink? JumpTitle(int number)
    {
        var (set, inSet) = _navigation.Titles[number - 1];
        _set = set;
        return JumpSetTitle(inSet);
    }

    private DvdLink? JumpSetTitle(int inSet)
    {
        if (Domain != DvdDomain.Title)
        {
            _system[3] = 1;
        }

        Domain = DvdDomain.Title;
        _system[4] = (ushort)FindTitle(_set, inSet);
        _system[5] = (ushort)inSet;
        _system[7] = 1;

        // A title starts at the chain marked as its entry, or at its first chapter
        var id = 0x80 | inSet;
        var chains = Chains;
        for (var i = 0; i < chains.Count; i++)
        {
            if (chains[i].EntryId == id)
            {
                return PlayChain(i + 1);
            }
        }

        return SetChapter(inSet, 1) ? PlayChainFromProgram() : Stop();
    }

    private bool SetChapter(int inSet, int chapter)
    {
        if (!_navigation.Sets.TryGetValue(_set, out var set)
            || inSet < 1
            || inSet > set.Chapters.Count
            || chapter < 1
            || chapter > set.Chapters[inSet - 1].Count)
        {
            return false;
        }

        (_chain, _program) = set.Chapters[inSet - 1][chapter - 1];
        _system[4] = (ushort)FindTitle(_set, inSet);
        _system[5] = (ushort)inSet;
        _system[6] = (ushort)_chain;
        _system[7] = (ushort)chapter;
        return Chain is not null;
    }

    private int FindTitle(int set, int inSet)
    {
        for (var i = 0; i < _navigation.Titles.Count; i++)
        {
            if (_navigation.Titles[i] == (set, inSet))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private int FindMenu(int menu)
    {
        var chains = Chains;
        for (var i = 0; i < chains.Count; i++)
        {
            if (chains[i].EntryId == (0x80 | menu))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private void Remember(int cell)
    {
        if (Domain != DvdDomain.Title)
        {
            return;
        }

        _resumeSet = _set;
        _resumeChain = _chain;
        _resumeCell = cell > 0 ? cell : _cell;
        Array.Copy(_system, 4, _resumeSystem, 0, 5);
    }

    private DvdLink? Resume(int button)
    {
        if (_resumeSet == 0)
        {
            return Stop();
        }

        Domain = DvdDomain.Title;
        _set = _resumeSet;
        _chain = _resumeChain;
        _cell = _resumeCell;
        Array.Copy(_resumeSystem, 0, _system, 4, 5);
        Highlight(button);
        return FindProgram() ? null : AfterChain();
    }

    private DvdLink? PlayChain(int number)
    {
        if (number < 1 || number > Chains.Count)
        {
            return Stop();
        }

        _chain = number;
        if (Domain == DvdDomain.Title)
        {
            _system[6] = (ushort)number;
        }

        return PlayChain();
    }

    private DvdLink? PlayChain()
    {
        _program = 1;
        return PlayChainFromProgram();
    }

    private DvdLink? PlayChainFromProgram()
    {
        _cell = 0;
        var chain = Chain;
        if (chain is null)
        {
            return Stop();
        }

        return Run(chain.Pre) ?? PlayProgram();
    }

    private DvdLink? PlayProgram()
    {
        var programs = Chain?.Programs ?? [];
        if (_program < 1 || _program > programs.Length)
        {
            return AfterChain();
        }

        _cell = programs[_program - 1];
        return PlayCell();
    }

    // Null means: there is a cell to play now
    private DvdLink? PlayCell()
    {
        var chain = Chain;
        if (chain is null || _cell < 1 || _cell > chain.Cells.Length)
        {
            return AfterChain();
        }

        var cell = chain.Cells[_cell - 1];
        if (cell is { BlockMode: 1, BlockType: 1 })
        {
            // The chosen camera angle, if the block has that many
            var wanted = _cell + Math.Max(1, (int)_system[3]) - 1;
            if (wanted <= chain.Cells.Length && chain.Cells[wanted - 1].BlockMode != 0)
            {
                _cell = wanted;
            }
        }

        return FindProgram() ? null : AfterChain();
    }

    private DvdLink? AfterCell(DvdProgramChain chain)
    {
        var cell = chain.Cells[_cell - 1];
        if (cell.Command > 0 && cell.Command <= chain.CellCommands.Length && Run([chain.CellCommands[cell.Command - 1]]) is { } link)
        {
            return link;
        }

        // Skip the other camera angles
        if (cell.BlockMode != 0)
        {
            while (_cell < chain.Cells.Length && chain.Cells[_cell - 1].BlockMode != 3)
            {
                _cell++;
            }
        }

        _cell++;
        return PlayCell();
    }

    private DvdLink? AfterChain()
    {
        var chain = Chain;
        return chain is null ? Stop() : Run(chain.Post) ?? PlayChain(chain.Next);
    }

    private bool FindProgram()
    {
        var chain = Chain;
        if (chain is null || _cell < 1 || _cell > chain.Cells.Length)
        {
            return false;
        }

        _program = 1;
        while (_program < chain.Programs.Length && chain.Programs[_program] <= _cell)
        {
            _program++;
        }

        if (Domain == DvdDomain.Title && _navigation.Sets.TryGetValue(_set, out var set) && _system[5] >= 1 && _system[5] <= set.Chapters.Count)
        {
            // Keep the chapter number in step, as the disc's commands can ask for it
            var chapters = set.Chapters[_system[5] - 1];
            for (var i = chapters.Count - 1; i >= 0; i--)
            {
                if (chapters[i].Chain == _chain && chapters[i].Program <= _program)
                {
                    _system[7] = (ushort)(i + 1);
                    break;
                }
            }
        }

        return true;
    }
}
