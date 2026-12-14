using System.Buffers;
using System.Text;

namespace RobotSim.Core.Persistence;

/// <summary>在单个已打开文件句柄内读取 UTF-8 文本并执行字节上限。</summary>
internal static class BoundedTextFileReader
{
    private const int BufferBytes = 81_920;

    public static string ReadAllText(
        string path,
        long maxBytes,
        string documentName)
    {
        ValidateArguments(path, maxBytes, documentName);
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            BufferBytes,
            FileOptions.SequentialScan);
        if (stream.Length > maxBytes)
        {
            throw new InvalidDataException(
                $"{documentName}超过 {maxBytes} 字节上限。");
        }

        var content = new ArrayBufferWriter<byte>(
            (int)Math.Min(stream.Length, Math.Min(maxBytes, int.MaxValue)));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferBytes);
        try
        {
            long totalBytes = 0;
            while (true)
            {
                int read = stream.Read(buffer, 0, BufferBytes);
                if (read == 0)
                {
                    break;
                }

                totalBytes += read;
                if (totalBytes > maxBytes)
                {
                    throw new InvalidDataException(
                        $"{documentName}超过 {maxBytes} 字节上限。");
                }

                content.Write(buffer.AsSpan(0, read));
            }

            return Decode(content.WrittenSpan, documentName);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static async Task<string> ReadAllTextAsync(
        string path,
        long maxBytes,
        string documentName,
        CancellationToken cancellationToken = default)
    {
        ValidateArguments(path, maxBytes, documentName);
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            BufferBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > maxBytes)
        {
            throw new InvalidDataException(
                $"{documentName}超过 {maxBytes} 字节上限。");
        }

        var content = new ArrayBufferWriter<byte>(
            (int)Math.Min(stream.Length, Math.Min(maxBytes, int.MaxValue)));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferBytes);
        try
        {
            long totalBytes = 0;
            while (true)
            {
                int read = await stream.ReadAsync(
                    buffer.AsMemory(0, BufferBytes),
                    cancellationToken);
                if (read == 0)
                {
                    break;
                }

                totalBytes += read;
                if (totalBytes > maxBytes)
                {
                    throw new InvalidDataException(
                        $"{documentName}超过 {maxBytes} 字节上限。");
                }

                content.Write(buffer.AsSpan(0, read));
            }

            return Decode(content.WrittenSpan, documentName);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void ValidateArguments(
        string path,
        long maxBytes,
        string documentName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentName);
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }
    }

    private static string Decode(
        ReadOnlySpan<byte> bytes,
        string documentName)
    {
        ReadOnlySpan<byte> utf8Preamble = Encoding.UTF8.Preamble;
        if (bytes.StartsWith(utf8Preamble))
        {
            bytes = bytes[utf8Preamble.Length..];
        }

        try
        {
            return new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: false,
                    throwOnInvalidBytes: true)
                .GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException(
                $"{documentName}不是有效 UTF-8。",
                ex);
        }
    }
}
