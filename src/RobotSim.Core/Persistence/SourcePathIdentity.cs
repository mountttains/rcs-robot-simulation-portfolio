namespace RobotSim.Core.Persistence;

/// <summary>
/// BCL 路径身份规范化：解析最终目录/链接目标，并按平台路径规则比较。
/// 该身份不能识别共享同一文件数据的硬链接别名。
/// </summary>
internal static class SourcePathIdentity
{
    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    public static string Resolve(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        FileSystemInfo source = Directory.Exists(fullPath)
            ? new DirectoryInfo(fullPath)
            : new FileInfo(fullPath);
        FileSystemInfo? finalTarget =
            source.ResolveLinkTarget(returnFinalTarget: true);
        return Path.GetFullPath(finalTarget?.FullName ?? fullPath);
    }
}
