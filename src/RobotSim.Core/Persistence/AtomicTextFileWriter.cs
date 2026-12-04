using System.Text;

namespace RobotSim.Core.Persistence;

/// <summary>同目录唯一临时文件写入后原子替换目标。</summary>
internal static class AtomicTextFileWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteAndFlushTemporaryFile(
        string temporaryPath,
        string content,
        long maxBytes,
        string documentName)
    {
        ValidateTemporaryFileArguments(
            temporaryPath,
            content,
            maxBytes,
            documentName);
        byte[] bytes = Utf8NoBom.GetBytes(content);
        EnsureSize(bytes.Length, maxBytes, documentName);
        using var stream = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    public static async Task WriteAndFlushTemporaryFileAsync(
        string temporaryPath,
        string content,
        long maxBytes,
        string documentName,
        CancellationToken cancellationToken = default)
    {
        ValidateTemporaryFileArguments(
            temporaryPath,
            content,
            maxBytes,
            documentName);
        byte[] bytes = Utf8NoBom.GetBytes(content);
        EnsureSize(bytes.Length, maxBytes, documentName);
        await using var stream = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            useAsync: true);
        await stream.WriteAsync(bytes, cancellationToken);
        await stream.FlushAsync(cancellationToken);
        stream.Flush(flushToDisk: true);
    }

    public static async Task WriteAllTextAsync(
        string destination,
        string content,
        long maxBytes,
        string documentName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentName);
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        int byteCount = Utf8NoBom.GetByteCount(content);
        if (byteCount > maxBytes)
        {
            throw new InvalidOperationException(
                $"{documentName}序列化后超过 {maxBytes} 字节上限。");
        }

        string fullPath = Path.GetFullPath(destination);
        string directory =
            Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(
            directory,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await WriteAndFlushTemporaryFileAsync(
                tempPath,
                content,
                maxBytes,
                documentName,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            AtomicFilePublisher.Publish(tempPath, fullPath);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // 保留原始写入或替换异常。
                }
                catch (UnauthorizedAccessException)
                {
                    // 保留原始写入或替换异常。
                }
            }
        }
    }

    private static void ValidateTemporaryFileArguments(
        string temporaryPath,
        string content,
        long maxBytes,
        string documentName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryPath);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentName);
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }
    }

    private static void EnsureSize(
        int byteCount,
        long maxBytes,
        string documentName)
    {
        if (byteCount > maxBytes)
        {
            throw new InvalidOperationException(
                $"{documentName}序列化后超过 {maxBytes} 字节上限。");
        }
    }
}
