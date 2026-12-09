using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Khylo.LiveTv.Sharing;

/// <summary>
/// The last stretch of a live channel, on disk. One writer adds to the end while any number of readers follow, each at its
/// own place, so one can be paused while the others watch live. It has a fixed size: the oldest part goes as new parts come.
/// </summary>
public sealed class ChannelBuffer : IDisposable
{
    /// <summary>The size of a piece of MPEG-TS video. Readers always start at the beginning of one.</summary>
    public const int PacketSize = 188;

    private readonly Lock _lock = new();
    private readonly string _pathPrefix;
    private readonly long _partSize;
    private readonly int _maxParts;
    private readonly LinkedList<Part> _parts = new();
    private readonly Queue<(long Time, long Position)> _marks = new();
    private TaskCompletionSource _more = NewSignal();
    private FileStream? _writer;
    private long _end;
    private int _readers;
    private bool _isFinished;

    /// <summary>Initializes a new instance of the <see cref="ChannelBuffer"/> class.</summary>
    /// <param name="pathPrefix">The start of the names of the files to use.</param>
    /// <param name="maxBytes">How much to keep.</param>
    /// <param name="partSize">The size of one file.</param>
    public ChannelBuffer(string pathPrefix, long maxBytes, long partSize = 32L * 1024 * 1024)
    {
        _pathPrefix = pathPrefix;
        _partSize = partSize / PacketSize * PacketSize;
        _maxParts = (int)Math.Max(2, maxBytes / _partSize);
    }

    /// <summary>Gets how many readers there are.</summary>
    public int Readers => Volatile.Read(ref _readers);

    /// <summary>Adds video to the end. Only whole packets may be added.</summary>
    /// <param name="data">The video.</param>
    public void Write(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            if (_writer is null || _writer.Position >= _partSize)
            {
                StartPart();
            }

            var now = (int)Math.Min(data.Length, _partSize - _writer!.Position);
            _writer.Write(data[..now]);
            data = data[now..];
            TaskCompletionSource signal;
            lock (_lock)
            {
                _end += now;
                var time = Environment.TickCount64;
                _marks.Enqueue((time, _end));
                while (_marks.Count > 1 && time - _marks.Peek().Time > 10_000)
                {
                    _marks.Dequeue();
                }

                signal = _more;
                _more = NewSignal();
            }

            signal.TrySetResult();
        }
    }

    /// <summary>Says that nothing more is coming. Readers get what is left, then the end.</summary>
    public void Finish()
    {
        lock (_lock)
        {
            _isFinished = true;
            _more.TrySetResult();
        }
    }

    /// <summary>Starts reading, a moment behind live so that the picture is there at once.</summary>
    /// <param name="behind">How far behind.</param>
    /// <returns>The stream. It waits for new video and ends only when the channel does.</returns>
    public Stream OpenReader(TimeSpan behind)
    {
        lock (_lock)
        {
            var since = Environment.TickCount64 - (long)behind.TotalMilliseconds;
            var start = _parts.First?.Value.Start ?? 0;
            foreach (var mark in _marks)
            {
                if (mark.Time > since)
                {
                    break;
                }

                start = mark.Position;
            }

            _readers++;
            return new Reader(this, start);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Finish();
        _writer?.Dispose();
        lock (_lock)
        {
            foreach (var part in _parts)
            {
                Delete(part);
            }

            _parts.Clear();
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Delete(Part part)
    {
        try
        {
            File.Delete(part.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache cleanup takes it later
        }
    }

    private void StartPart()
    {
        _writer?.Dispose();
        var path = string.Create(CultureInfo.InvariantCulture, $"{_pathPrefix}.{Guid.NewGuid():N}.ts");
        _writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 0);
        lock (_lock)
        {
            _parts.AddLast(new Part(path, _end));
            while (_parts.Count > _maxParts)
            {
                // A reader still inside it keeps its place: the file goes when that reader moves on
                Delete(_parts.First!.Value);
                _parts.RemoveFirst();
            }
        }
    }

    private Part? FindPart(long position)
    {
        for (var node = _parts.Last; node is not null; node = node.Previous)
        {
            if (node.Value.Start <= position)
            {
                return node.Value;
            }
        }

        return null;
    }

    private sealed record Part(string Path, long Start);

    private sealed class Reader : Stream
    {
        private readonly ChannelBuffer _buffer;
        private Part? _part;
        private FileStream? _file;
        private long _position;
        private bool _isClosed;

        public Reader(ChannelBuffer buffer, long position)
        {
            _buffer = buffer;
            _position = position;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
            => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                Task more;
                long available;
                lock (_buffer._lock)
                {
                    more = _buffer._more.Task;
                    available = FindPlace();
                    if (available == 0 && _buffer._isFinished)
                    {
                        return 0;
                    }
                }

                if (available == 0)
                {
                    await more.WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var read = await RandomAccess.ReadAsync(_file!.SafeFileHandle, buffer[..(int)Math.Min(buffer.Length, available)], _position - _part!.Start, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return 0;
                }

                _position += read;
                return read;
            }
        }

        public override void Flush()
        {
            // Nothing to write
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_isClosed)
            {
                _isClosed = true;
                _file?.Dispose();
                Interlocked.Decrement(ref _buffer._readers);
            }

            base.Dispose(disposing);
        }

        // Opens the file holding this reader's place, and says how much can be read from it now
        private long FindPlace()
        {
            if (_part is null || _position >= _part.Start + _buffer._partSize)
            {
                var part = _buffer.FindPart(_position);
                if (part is null)
                {
                    // Paused for longer than the buffer is long: go on from the oldest part there is
                    part = _buffer._parts.First?.Value;
                    if (part is null)
                    {
                        return 0;
                    }

                    _position = part.Start;
                }

                if (part != _part)
                {
                    _file?.Dispose();
                    _file = new FileStream(part.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.Asynchronous);
                    _part = part;
                }
            }

            return Math.Min(_buffer._end, _part.Start + _buffer._partSize) - _position;
        }
    }
}
