using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace Khylo.Controller.Dvd;

/// <summary>
/// Draws what a disc lays over its menu video. A highlight is the disc's own picture with its colours changed inside
/// the button, so it's drawn here once for every button and the apps only have to show it.
/// </summary>
internal static class DvdOverlay
{
    private const int PictureWidth = 720;

    /// <summary>Draws the picture over a menu.</summary>
    /// <param name="page">The page of buttons.</param>
    /// <param name="palette">The colours.</param>
    /// <param name="height">The height of the disc's picture.</param>
    /// <param name="button">The selected button (0 for none).</param>
    /// <param name="pressed">Whether it's being pressed.</param>
    /// <returns>A see-through PNG.</returns>
    public static byte[] Draw(DvdButtonPage page, uint[] palette, int height, int button, bool pressed)
    {
        // One row is a filter byte, then red, green, blue and visibility for every pixel
        const int Row = 1 + (PictureWidth * 4);
        var image = new byte[Row * height];
        if (page.GetPicture() is { } picture && palette.Length == 16)
        {
            var selected = button >= 1 && button <= page.Buttons.Count ? page.Buttons[button - 1] : null;
            var highlight = GetColors(page, selected, pressed);
            for (var y = 0; y < picture.Height && picture.Top + y < height; y++)
            {
                for (var x = 0; x < picture.Width && picture.Left + x < PictureWidth; x++)
                {
                    var colors = selected is not null && highlight is not null && IsInside(selected, picture.Left + x, picture.Top + y) ? highlight.Value : picture.Colors;
                    var pixel = picture.Pixels[(y * picture.Width) + x];
                    var visible = (colors >> (pixel * 4)) & 15;
                    if (visible == 0)
                    {
                        continue;
                    }

                    var rgb = palette[(colors >> (16 + (pixel * 4))) & 15];
                    var o = ((picture.Top + y) * Row) + 1 + ((picture.Left + x) * 4);
                    image[o] = (byte)(rgb >> 16);
                    image[o + 1] = (byte)(rgb >> 8);
                    image[o + 2] = (byte)rgb;
                    image[o + 3] = (byte)(visible * 17);
                }
            }
        }

        return ToPng(image, PictureWidth, height);
    }

    /// <summary>Whether the disc draws anything when a button is selected.</summary>
    /// <param name="page">The page of buttons.</param>
    /// <param name="picture">The page's picture.</param>
    /// <param name="button">The button.</param>
    /// <returns>True when a highlight can be seen.</returns>
    public static bool HasHighlight(DvdButtonPage page, DvdSubpicture? picture, DvdButton button)
    {
        if (picture is null || GetColors(page, button, false) is not { } colors || colors == picture.Colors)
        {
            return false;
        }

        for (var y = Math.Max(0, button.Top - picture.Top); y < picture.Height && picture.Top + y <= button.Bottom; y++)
        {
            for (var x = Math.Max(0, button.Left - picture.Left); x < picture.Width && picture.Left + x <= button.Right; x++)
            {
                if (((colors >> (picture.Pixels[(y * picture.Width) + x] * 4)) & 15) != 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsInside(DvdButton button, int x, int y) => x >= button.Left && x <= button.Right && y >= button.Top && y <= button.Bottom;

    private static uint? GetColors(DvdButtonPage page, DvdButton? button, bool pressed)
        => button is null || button.Colors == 0 || page.Colors.Length < 6 ? null : page.Colors[((button.Colors - 1) * 2) + (pressed ? 1 : 0)];

    private static byte[] ToPng(byte[] rows, int width, int height)
    {
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(png, "IHDR"u8, header);

        using (var packed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, true))
            {
                zlib.Write(rows);
            }

            WriteChunk(png, "IDAT"u8, packed.ToArray());
        }

        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteChunk(MemoryStream png, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(name);
        png.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(0xFFFFFFFF, name), data));
        png.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return crc;
    }
}
