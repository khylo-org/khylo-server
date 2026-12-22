using System;
using System.Buffers.Binary;
using System.Linq;
using Khylo.Controller.Dvd;
using Xunit;

namespace Khylo.Controller.Tests.Dvd;

public class DvdMachineTests
{
    private const int Sector = 2048;

    /// <summary>A disc made of nothing but a starting program with the given commands.</summary>
    private static DvdNavigation Disc(params ulong[] commands)
    {
        var index = new byte[Sector * 4];
        const int Start = 0x400;
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(0x84), Start);
        BinaryPrimitives.WriteUInt16BigEndian(index.AsSpan(Start + 0xE4), 0xEC);
        BinaryPrimitives.WriteUInt16BigEndian(index.AsSpan(Start + 0xEC), (ushort)commands.Length);
        for (var i = 0; i < commands.Length; i++)
        {
            BinaryPrimitives.WriteUInt64BigEndian(index.AsSpan(Start + 0xEC + 8 + (i * 8)), commands[i]);
        }

        return DvdNavigation.Read([], name => name == "VIDEO_TS" ? index : null);
    }

    [Theory]
    [InlineData(0x0001000000000001)] // Goto line 1, forever
    [InlineData(0x3006000000000000)] // Jump to the starting program, forever
    [InlineData(0x30060001FFC00000)] // Jump to a menu that isn't there
    [InlineData(0x3002000000630000)] // Jump to a title that isn't there
    public void Start_DiscThatLeadsNowhere_Stops(ulong command)
    {
        var machine = new DvdMachine(Disc(command));
        machine.Start();
        Assert.True(machine.IsStopped);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AQ==")]
    public void Restore_Nonsense_IsRefused(string? state)
        => Assert.Null(DvdMachine.Restore(Disc(0), state));

    [Fact]
    public void Restore_PlaceThatIsNotOnTheDisc_IsRefused()
        => Assert.Null(DvdMachine.Restore(Disc(0), new DvdMachine(Disc(0)).Save()));

    [Theory]
    [InlineData("1-0-25966-3-1", true)]
    [InlineData("0-0-0-1-1", false)]
    [InlineData("4-0-0-1-1", false)]
    [InlineData("1-0-0-1", false)]
    [InlineData("1-0-0-1-../x", false)]
    [InlineData("1-0-0-1-99999999", false)]
    public void CellRef_OnlyTakesNumbers(string text, bool isValid)
    {
        Assert.Equal(isValid, DvdCellRef.TryParse(text, out var cell));
        if (isValid)
        {
            Assert.Equal(text, cell.ToString());
        }
    }

    [Fact]
    public void Subpicture_Decode_ReadsRunsAndColours()
    {
        // 8 x 2: the first line is four of colour 1 then the rest colour 2, the second line all colour 3
        byte[] data =
        [
            0, 34, 0, 9,
            0x41 | 0x10, 0x00, 0x02, 0x00, 0x03,
            0, 0, 0, 9, 0x03, 0x32, 0x10, 0x04, 0xFF, 0xF0, 0x05, 0x00, 0x00, 0x07, 0x00, 0x00, 0x01, 0x06, 0x00, 0x04, 0x00, 0x07, 0x01, 0xFF, 0
        ];
        data[4] = 0x11; // 0001 0001: a run of 4, colour 1
        data[5] = 0x00;
        data[6] = 0x02; // 0000 0000 0000 0010: to the end, colour 2
        data[7] = 0x00;
        data[8] = 0x03;

        var picture = DvdSubpicture.Decode(data);
        Assert.NotNull(picture);
        Assert.Equal((8, 2), (picture.Width, picture.Height));
        Assert.Equal([1, 1, 1, 1, 2, 2, 2, 2], picture.Pixels.Take(8).Select(p => (int)p));
        Assert.All(picture.Pixels.Skip(8), p => Assert.Equal(3, p));
        Assert.Equal(0x3210FFF0u, picture.Colors);
    }

    [Fact]
    public void Subpicture_Decode_Nonsense_IsRefused()
        => Assert.Null(DvdSubpicture.Decode([0, 8, 255, 255, 1, 2, 3, 4]));
}
