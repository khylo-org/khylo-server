using System;

namespace Khylo.LiveTv.Sharing;

/// <summary>
/// Passes on whole MPEG-TS packets only. A connection can end halfway through a packet, and the next one can start halfway,
/// so without this every reconnect would garble the picture for good.
/// </summary>
public sealed class PacketAligner
{
    private const byte Sync = 0x47;
    private const int Size = ChannelBuffer.PacketSize;

    private readonly byte[] _rest = new byte[Size * 3];
    private int _length;
    private bool _isInStep;

    /// <summary>Takes in video as it arrives.</summary>
    /// <param name="data">The video.</param>
    /// <param name="write">Gets the whole packets.</param>
    public void Add(ReadOnlySpan<byte> data, Action<ReadOnlySpan<byte>> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        while (data.Length > 0)
        {
            if (_length == 0 && _isInStep)
            {
                // Pass on everything that is whole
                var whole = 0;
                while (whole + Size <= data.Length && data[whole] == Sync)
                {
                    whole += Size;
                }

                _isInStep = whole + Size > data.Length || whole > 0;
                if (whole > 0)
                {
                    write(data[..whole]);
                    data = data[whole..];
                    continue;
                }
            }

            var take = Math.Min(data.Length, _rest.Length - _length);
            data[..take].CopyTo(_rest.AsSpan(_length));
            _length += take;
            data = data[take..];
            Drain(write);
        }
    }

    /// <summary>Forgets a half packet, for a new connection.</summary>
    public void Reset()
    {
        _length = 0;
        _isInStep = false;
    }

    private void Drain(Action<ReadOnlySpan<byte>> write)
    {
        var at = 0;
        while (at < _length)
        {
            if (_rest[at] != Sync)
            {
                at++;
                continue;
            }

            // Two in a row a packet apart: this is really the start of one
            if (at + Size >= _length)
            {
                break;
            }

            if (_rest[at + Size] == Sync)
            {
                write(_rest.AsSpan(at, Size));
                at += Size;
                _isInStep = true;
            }
            else
            {
                at++;
            }
        }

        _rest.AsSpan(at, _length - at).CopyTo(_rest);
        _length -= at;
    }
}
