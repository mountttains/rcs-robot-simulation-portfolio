namespace RobotSim.Core.Persistence;

/// <summary>
/// 把同目录临时文件原子发布为目标文件。
/// </summary>
internal static class AtomicFilePublisher
{
    public static void Publish(string temporaryPath, string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        string fullTemporaryPath = Path.GetFullPath(temporaryPath);
        string fullPath = Path.GetFullPath(destination);
        if (!File.Exists(fullTemporaryPath))
        {
            throw new FileNotFoundException(
                "原子写入临时文件不存在。",
                fullTemporaryPath);
        }

        if (Directory.Exists(fullPath))
        {
            throw new IOException($"原子写入目标不能是目录：{fullPath}");
        }

        string temporaryDirectory = Path.GetDirectoryName(fullTemporaryPath)
            ?? throw new IOException("原子写入临时文件缺少目录。");
        string destinationDirectory = Path.GetDirectoryName(fullPath)
            ?? throw new IOException("原子写入目标缺少目录。");
        StringComparison pathComparison =
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
        if (!string.Equals(
                temporaryDirectory,
                destinationDirectory,
                pathComparison))
        {
            throw new IOException(
                "原子写入临时文件和目标必须位于同一目录。");
        }

        try
        {
            File.Move(fullTemporaryPath, fullPath);
        }
        catch (IOException) when (File.Exists(fullPath))
        {
            // Another writer may have created the target after the
            // directory check. Replace is atomic and preserves metadata.
            File.Replace(
                fullTemporaryPath,
                fullPath,
                destinationBackupFileName: null);
        }
    }
}
