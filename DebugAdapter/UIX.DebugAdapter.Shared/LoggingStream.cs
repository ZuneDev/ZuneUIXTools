using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Microsoft.Iris.DebugAdapter;

public class LoggingStream(Stream stream) : Stream
{
    public LoggingStream(Stream stream, EventHandler<ArraySegment<byte>>? onRead, EventHandler<ArraySegment<byte>>? onWrite)
        : this(stream)
    {
        OnRead += onRead;
        OnWrite += onWrite;
    }

    public Stream InnerStream { get; } = stream;

    public event EventHandler<ArraySegment<byte>>? OnRead;
    public event EventHandler<ArraySegment<byte>>? OnWrite;

    public override bool CanRead => InnerStream.CanRead;

    public override bool CanSeek => InnerStream.CanSeek;

    public override bool CanWrite => InnerStream.CanWrite;

    public override long Length => InnerStream.Length;

    public override long Position { get => InnerStream.Position; set => InnerStream.Position = value; }

    public override void Flush()
    {
        InnerStream.Flush();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var length = InnerStream.Read(buffer, offset, count);
        OnRead?.Invoke(this, new(buffer, offset, length));
        return length;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        return InnerStream.Seek(offset, origin);
    }

    public override void SetLength(long value)
    {
        InnerStream.SetLength(value);
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        OnWrite?.Invoke(this, new(buffer, offset, count));
        InnerStream.Write(buffer, offset, count);
    }

    // Stream's default Memory<byte>/Task-based overloads fall back to the legacy
    // Begin/EndRead(Write) APM shim, which blocks a real thread for the duration
    // of the call. OmniSharp's WithInput/WithOutput wrap this stream in a
    // Nerdbank.Streams PipeReader/PipeWriter that pumps it via genuine async I/O
    // on the ThreadPool; without these overrides every "async" read/write on a
    // full-duplex pipe (same stream serving both directions) parks a pool thread,
    // and the read side is parked for the life of the connection. Under a
    // starved pool that stalls request handling and looks like a deadlock.
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        var length = await InnerStream.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        OnRead?.Invoke(this, new(buffer, offset, length));
        return length;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var length = await InnerStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)buffer, out var segment))
            OnRead?.Invoke(this, new(segment.Array!, segment.Offset, length));
        return length;
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        OnWrite?.Invoke(this, new(buffer, offset, count));
        await InnerStream.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(buffer, out var segment))
            OnWrite?.Invoke(this, new(segment.Array!, segment.Offset, segment.Count));
        await InnerStream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => InnerStream.FlushAsync(cancellationToken);

    protected override void Dispose(bool disposing)
    {
        InnerStream.Dispose();
    }

#if NET6_0_OR_GREATER
    public override ValueTask DisposeAsync() => InnerStream.DisposeAsync();
#endif
}
