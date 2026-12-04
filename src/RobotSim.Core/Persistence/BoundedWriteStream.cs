namespace RobotSim.Core.Persistence;

/// <summary>限制累计写入字节数的只写流，不拥有内部流生命周期。</summary>
internal sealed class BoundedWriteStream : Stream
{
    private readonly Stream _inner;
    private readonly long _maxBytes;
    private long _bytesWritten;

    public BoundedWriteStream(Stream inner, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(inner);
        if (!inner.CanWrite)
        {
            throw new ArgumentException("内部流必须可写。", nameof(inner));
        }

        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        _inner = inner;
        _maxBytes = maxBytes;
    }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => _inner.CanWrite;

    public override long Length =>
        throw new NotSupportedException("有界写入流不支持长度查询。");

    public override long Position
    {
        get => throw new NotSupportedException("有界写入流不支持位置查询。");
        set => throw new NotSupportedException("有界写入流不支持位置设置。");
    }

    public override void Flush() => _inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) =>
        _inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("有界写入流不支持读取。");

    public override long Seek(long offset, SeekOrigin origin) =>
        throw new NotSupportedException("有界写入流不支持定位。");

    public override void SetLength(long value) =>
        throw new NotSupportedException("有界写入流不支持调整长度。");

    public override void Write(byte[] buffer, int offset, int count)
    {
        EnsureCapacity(count);
        _inner.Write(buffer, offset, count);
        _bytesWritten += count;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        EnsureCapacity(buffer.Length);
        _inner.Write(buffer);
        _bytesWritten += buffer.Length;
    }

    public override Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken) =>
        WriteAsync(
            buffer.AsMemory(offset, count),
            cancellationToken).AsTask();

    public override ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        EnsureCapacity(buffer.Length);
        return WriteAndCountAsync(buffer, cancellationToken);
    }

    private async ValueTask WriteAndCountAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken)
    {
        await _inner.WriteAsync(buffer, cancellationToken);
        _bytesWritten += buffer.Length;
    }

    private void EnsureCapacity(int byteCount)
    {
        if (byteCount < 0 || byteCount > _maxBytes - _bytesWritten)
        {
            throw new InvalidDataException(
                $"写入超过 {_maxBytes} 字节上限。");
        }
    }
}
