using System;

namespace Khylo.Controller.Dvd;

/// <summary>A picture with four colours that a disc lays over its video: subtitles, and the menus' highlights.</summary>
internal sealed class DvdSubpicture
{
    private DvdSubpicture(int left, int top, int width, int height)
    {
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        Pixels = new byte[width * height];
    }

    /// <summary>Gets the left edge.</summary>
    public int Left { get; }

    /// <summary>Gets the top edge.</summary>
    public int Top { get; }

    /// <summary>Gets the width.</summary>
    public int Width { get; }

    /// <summary>Gets the height.</summary>
    public int Height { get; }

    /// <summary>Gets the pixels, each 0 to 3.</summary>
    public byte[] Pixels { get; }

    /// <summary>Gets the normal colours: palette numbers in the high half, visibility in the low half.</summary>
    public uint Colors { get; private init; }

    /// <summary>Reads a picture.</summary>
    /// <param name="data">The whole packet.</param>
    /// <returns>The picture, or null when it can't be read.</returns>
    public static DvdSubpicture? Decode(byte[] data)
    {
        try
        {
            return DecodeCore(data);
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static int U16(byte[] b, int o) => (b[o] << 8) | b[o + 1];

    private static DvdSubpicture? DecodeCore(byte[] data)
    {
        uint palette = 0;
        uint contrast = 0;
        (int X1, int X2, int Y1, int Y2)? area = null;
        (int Even, int Odd)? fields = null;

        var at = U16(data, 2);
        for (var guard = 0; guard < 64; guard++)
        {
            var next = U16(data, at + 2);
            var o = at + 4;
            var done = false;
            while (!done)
            {
                switch (data[o++])
                {
                    case 0x00 or 0x01 or 0x02:
                        break;
                    case 0x03:
                        palette = (uint)U16(data, o);
                        o += 2;
                        break;
                    case 0x04:
                        // A fade-in ends at its strongest, and a fade-out mustn't hide the menu
                        contrast = Math.Max(contrast, (uint)U16(data, o));
                        o += 2;
                        break;
                    case 0x05:
                        area ??= (
                            (data[o] << 4) | (data[o + 1] >> 4),
                            ((data[o + 1] & 15) << 8) | data[o + 2],
                            (data[o + 3] << 4) | (data[o + 4] >> 4),
                            ((data[o + 4] & 15) << 8) | data[o + 5]);
                        o += 6;
                        break;
                    case 0x06:
                        fields ??= (U16(data, o), U16(data, o + 2));
                        o += 4;
                        break;
                    case 0x07:
                        o += Math.Max(2, U16(data, o));
                        break;
                    default:
                        done = true;
                        break;
                }
            }

            if (next <= at)
            {
                break;
            }

            at = next;
        }

        if (area is not { } a || fields is not { } f || a.X2 < a.X1 || a.Y2 < a.Y1 || a.X2 >= 1024 || a.Y2 >= 1024)
        {
            return null;
        }

        var picture = new DvdSubpicture(a.X1, a.Y1, a.X2 - a.X1 + 1, a.Y2 - a.Y1 + 1) { Colors = (palette << 16) | contrast };
        picture.ReadField(data, f.Even, 0);
        picture.ReadField(data, f.Odd, 1);
        return picture;
    }

    // Runs of one colour, in 4, 8, 12 or 16 bits: the length, then two bits of colour
    private void ReadField(byte[] data, int offset, int firstLine)
    {
        var nibble = offset * 2;
        int Next()
        {
            var at = nibble / 2;
            var value = at >= data.Length ? 0 : data[at];
            return (nibble++ & 1) == 0 ? value >> 4 : value & 15;
        }

        for (var y = firstLine; y < Height; y += 2)
        {
            var x = 0;
            while (x < Width)
            {
                var code = Next();
                if (code < 0x4)
                {
                    code = (code << 4) | Next();
                    if (code < 0x10)
                    {
                        code = (code << 4) | Next();
                        if (code < 0x40)
                        {
                            code = (code << 4) | Next();
                        }
                    }
                }

                var run = code >> 2;
                if (run == 0 || run > Width - x)
                {
                    run = Width - x;
                }

                Pixels.AsSpan((y * Width) + x, run).Fill((byte)(code & 3));
                x += run;
            }

            nibble = (nibble + 1) & ~1;
        }
    }
}
