using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Khylo.Controller.Dvd;

/// <summary>Reads the buttons and highlight pictures out of a cell's video.</summary>
internal sealed class DvdCellReader
{
    private const int Sector = DvdDisc.Sector;
    private const int MaxPages = 60;

    // Highlight pictures come at the start, so a long cell is only skimmed after this
    private const long ReadInFull = 48L * 1024 * 1024 / Sector;

    // A title is only looked at briefly: its buttons, if it has any, are there from the start
    private const int TitleUnits = 12;

    private readonly byte[] _pack = new byte[Sector];
    private readonly List<DvdButtonPage> _pages = [];
    private readonly Dictionary<int, List<(double Seconds, byte[] Data)>> _pictures = [];
    private readonly Dictionary<int, (double Seconds, MemoryStream Data)> _partial = [];
    private readonly bool _wide;
    private long _firstTime = -1;

    private DvdCellReader(bool wide)
    {
        _wide = wide;
    }

    /// <summary>Reads a cell.</summary>
    /// <param name="navigation">The disc's navigation.</param>
    /// <param name="cell">The cell.</param>
    /// <returns>What it holds.</returns>
    public static DvdCellContent Read(DvdNavigation navigation, DvdCellRef cell)
    {
        if (navigation.FindCell(cell) is not { } found)
        {
            return new DvdCellContent();
        }

        var reader = new DvdCellReader(navigation.GetPicture(cell).IsWide);
        try
        {
            reader.ReadSectors(navigation.GetSegments(cell), cell.Domain == DvdDomain.Title ? TitleUnits : int.MaxValue);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or IndexOutOfRangeException)
        {
            // Use what could be read
        }

        if (!reader._pages.Any(p => p.Buttons.Count > 0))
        {
            return new DvdCellContent();
        }

        reader.AttachPictures(found.Chain);
        return new DvdCellContent { Pages = reader._pages };
    }

    private static int U16(byte[] b, int o) => (b[o] << 8) | b[o + 1];

    private static long U32(byte[] b, int o) => ((long)U16(b, o) << 16) | (uint)U16(b, o + 2);

    private void ReadSectors(IReadOnlyList<DvdSegment> segments, int maxUnits)
    {
        long position = 0;
        var units = 0;
        foreach (var segment in segments)
        {
            using var file = new FileStream(segment.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024);
            var sectors = segment.Length / Sector;
            for (long s = 0; s < sectors; s++)
            {
                file.Seek(segment.Start + (s * Sector), SeekOrigin.Begin);
                file.ReadExactly(_pack, 0, Sector);
                if (U32(_pack, 0) != 0x1BA)
                {
                    continue;
                }

                // The first pack of every half second or so carries the buttons, and the way to the next one
                if (U32(_pack, 0x26) == 0x1BF && _pack[0x2C] == 0 && U32(_pack, 0x400) == 0x1BF)
                {
                    if (++units > maxUnits)
                    {
                        return;
                    }

                    ReadButtons(position + s);
                    if (position + s > ReadInFull)
                    {
                        s += Math.Min(U32(_pack, 0x407 + 8), sectors);
                    }
                }
                else
                {
                    ReadPicture();
                }
            }

            position += sectors;
        }
    }

    private void ReadButtons(long sector)
    {
        const int Info = 0x2D + 0x60;
        var unitStart = U32(_pack, 0x2D + 0x0C);
        _firstTime = _firstTime < 0 ? unitStart : _firstTime;
        var seconds = Math.Max(0, unitStart - _firstTime) / 90000.0;
        var status = U16(_pack, Info) & 3;
        var last = _pages.Count > 0 ? _pages[^1] : null;
        if (_pages.Count >= MaxPages || (status == 2 && last is { Buttons.Count: > 0 }))
        {
            return;
        }

        if (status == 0)
        {
            if (last is { Buttons.Count: > 0 })
            {
                _pages.Add(new DvdButtonPage { Seconds = seconds, Sector = sector });
            }

            return;
        }

        var shapes = U16(_pack, Info + 14);
        var groups = Math.Clamp((shapes >> 12) & 3, 1, 3);
        var perGroup = 36 / groups;
        var count = Math.Min(_pack[Info + 17] & 0x3F, perGroup);
        if (count == 0)
        {
            return;
        }

        var first = Info + 46 + (ChooseGroup(shapes, groups) * perGroup * 18);
        var buttons = new DvdButton[count];
        for (var i = 0; i < count; i++)
        {
            buttons[i] = ReadButton(first + (i * 18));
        }

        var colors = new uint[6];
        for (var i = 0; i < 6; i++)
        {
            colors[i] = (uint)U32(_pack, Info + 22 + (i * 4));
        }

        if (last is not null && last.Buttons.SequenceEqual(buttons) && last.Colors.SequenceEqual(colors))
        {
            return;
        }

        var from = U32(_pack, Info + 2);
        var within = from > unitStart && from - unitStart < 90000 ? (from - unitStart) / 90000.0 : 0;
        var selected = _pack[Info + 20] & 0x3F;
        _pages.Add(new DvdButtonPage
        {
            Seconds = seconds + within,
            Sector = sector,
            Buttons = buttons,
            Selected = selected <= count ? selected : 0,
            Colors = colors
        });
    }

    private DvdButton ReadButton(int o)
        => new(
            ((_pack[o] & 0x3F) << 4) | (_pack[o + 1] >> 4),
            ((_pack[o + 3] & 0x3F) << 4) | (_pack[o + 4] >> 4),
            ((_pack[o + 1] & 3) << 8) | _pack[o + 2],
            ((_pack[o + 4] & 3) << 8) | _pack[o + 5],
            _pack[o] >> 6,
            _pack[o + 3] >> 6 != 0,
            _pack[o + 6] & 0x3F,
            _pack[o + 7] & 0x3F,
            _pack[o + 8] & 0x3F,
            _pack[o + 9] & 0x3F,
            ((ulong)U32(_pack, o + 10) << 32) | (ulong)U32(_pack, o + 14));

    // Discs can hold separate button positions for widescreen, letterboxed and cropped pictures. Khylo always shows the
    // whole picture, so it wants the widescreen ones for a widescreen menu.
    private int ChooseGroup(int shapes, int groups)
    {
        for (var i = 0; i < groups; i++)
        {
            var shape = (shapes >> (8 - (i * 4))) & 7;
            if (_wide ? (shape & 1) != 0 : shape == 0)
            {
                return i;
            }
        }

        return 0;
    }

    private void ReadPicture()
    {
        var o = 14 + (_pack[13] & 7);
        while (o + 9 < Sector && U16(_pack, o) == 0 && _pack[o + 2] == 1)
        {
            var end = Math.Min(Sector, o + 6 + U16(_pack, o + 4));
            if (_pack[o + 3] == 0xBD)
            {
                var body = o + 9 + _pack[o + 8];
                if (body < end && (_pack[body] & 0xE0) == 0x20)
                {
                    AddPicture(o, body, end);
                }
            }

            o = end;
        }
    }

    private void AddPicture(int packet, int body, int end)
    {
        var stream = _pack[body] & 0x1F;
        if ((_pack[packet + 7] & 0x80) != 0)
        {
            // A time stamp starts a new picture
            var p = packet + 9;
            var time = ((long)(_pack[p] & 0x0E) << 29)
                | ((long)_pack[p + 1] << 22)
                | ((long)(_pack[p + 2] & 0xFE) << 14)
                | ((long)_pack[p + 3] << 7)
                | ((long)_pack[p + 4] >> 1);
            _partial[stream] = (Math.Max(0, time - Math.Max(0, _firstTime)) / 90000.0, new MemoryStream());
        }

        if (!_partial.TryGetValue(stream, out var building))
        {
            return;
        }

        building.Data.Write(_pack, body + 1, end - body - 1);
        var data = building.Data.GetBuffer();
        if (building.Data.Length < 4 || building.Data.Length < U16(data, 0))
        {
            return;
        }

        _partial.Remove(stream);
        if (!_pictures.TryGetValue(stream, out var list))
        {
            list = [];
            _pictures[stream] = list;
        }

        var finished = data.AsSpan(0, U16(data, 0)).ToArray();
        if (finished.Length >= 4 && list.Count < MaxPages && (list.Count == 0 || !list[^1].Data.AsSpan().SequenceEqual(finished)))
        {
            list.Add((building.Seconds, finished));
        }
    }

    private void AttachPictures(DvdProgramChain chain)
    {
        var stream = (int)((chain.Subpicture >> (_wide ? 16 : 24)) & 0x1F);
        if ((chain.Subpicture & 0x80000000) == 0 || !_pictures.TryGetValue(stream, out var pictures))
        {
            pictures = _pictures.OrderBy(p => p.Key).Select(p => p.Value).FirstOrDefault() ?? [];
        }

        foreach (var page in _pages.Where(p => p.Buttons.Count > 0))
        {
            // The last picture shown by then, or the first one after it
            page.PackedPicture = pictures.LastOrDefault(p => p.Seconds <= page.Seconds + 0.6).Data ?? (pictures.Count > 0 ? pictures[0].Data : null);
        }
    }
}
