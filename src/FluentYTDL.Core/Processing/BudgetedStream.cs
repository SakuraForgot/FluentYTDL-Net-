namespace FluentYTDL.Core.Processing;

/// <summary>
/// Read-only stream wrapper capping cumulative bytes read (default 8 MB) so malformed/hostile
/// local media headers cannot exhaust memory during <c>ATL.NET</c> tag inspection.
/// </summary>
public sealed class BudgetedStream : Stream
{
    public const long DefaultMaxReadBytes = 8L * 1024L * 1024L;

    private readonly Stream _inner;
    private readonly long _maxReadBytes;
    private readonly bool _leaveOpen;
    private long _bytesRead;

    public BudgetedStream(Stream inner, long maxReadBytes = DefaultMaxReadBytes, bool leaveOpen = false)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (maxReadBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxReadBytes));
        }

        _maxReadBytes = maxReadBytes;
        _leaveOpen = leaveOpen;
    }

    public long TotalBytesRead => _bytesRead;

    public bool BudgetExceeded => _bytesRead > _maxReadBytes;

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = _inner.Read(buffer, offset, count);
        AccountBytes(n);
        return n;
    }

    public override int Read(Span<byte> buffer)
    {
        int n = _inner.Read(buffer);
        AccountBytes(n);
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_leaveOpen)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private void AccountBytes(int n)
    {
        if (n <= 0)
        {
            return;
        }

        _bytesRead += n;
        if (_bytesRead > _maxReadBytes)
        {
            throw new InvalidDataException($"read_budget_exceeded:{_bytesRead}>{_maxReadBytes}");
        }
    }
}
