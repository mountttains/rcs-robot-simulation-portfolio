using System.Globalization;

namespace RobotSim.WesConsole;

internal static class Program
{
    private static readonly System.Text.UTF8Encoding Utf8NoBom = new(false);

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        WesConsoleOptions options;
        string? reportPath;
        try
        {
            (options, reportPath) = ParseArguments(args);
        }
        catch (Exception ex) when (
            ex is ArgumentException or UriFormatException)
        {
            string? attemptedReportPath = TryExtractReportPath(args);
            bool wroteReport = false;
            Exception? writeError = null;
            if (attemptedReportPath is not null)
            {
                try
                {
                    string fullReportPath =
                        Path.GetFullPath(attemptedReportPath);
                    fullReportPath = ChooseFailureReportPath(fullReportPath);
                    string? directory = Path.GetDirectoryName(fullReportPath);
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    wroteReport = TryWriteReport(
                        fullReportPath,
                        new[]
                        {
                            $"WES console self-test {DateTimeOffset.Now:O}",
                            "CommandLine\tinvalid",
                            "ServerInstanceId\tunknown",
                            "SceneGeneration\tunknown",
                            "FAIL\t命令行参数",
                            $"{ex.GetType().Name}: {ex.Message}",
                        },
                        out writeError);
                    attemptedReportPath = fullReportPath;
                }
                catch (Exception reportException) when (
                    reportException is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
                        or System.Security.SecurityException)
                {
                    writeError = reportException;
                }
            }

            Console.Error.WriteLine(
                $"WES 控制台参数错误：{ex.Message}{Environment.NewLine}" +
                "用法：--url <http(s)://host:port/> --tcp <1-65535> " +
                "--udp <1-65535> --pickup <站点> --drop <站点> " +
                "[--window | --self-test [报告路径] | " +
                "--report <报告路径>]" +
                (attemptedReportPath is null
                    ? string.Empty
                    : $"{Environment.NewLine}报告：{attemptedReportPath} " +
                      (wroteReport
                          ? "已写入"
                          : $"写入失败 · {writeError?.Message ?? "未知错误"}")));
            Environment.ExitCode = 3;
            return;
        }

        if (reportPath is null)
        {
            Application.Run(new WesConsoleWindow(options));
            return;
        }

        RunSelfTestAsync(options, reportPath).GetAwaiter().GetResult();
    }

    private static async Task RunSelfTestAsync(
        WesConsoleOptions options,
        string reportPath)
    {
        try
        {
            string fullPath = Path.GetFullPath(reportPath);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var client = new WesConsoleClient(
                options.BaseAddress,
                options.TcpEventPort,
                options.UdpObservationPort);
            IReadOnlyList<WesSelfTestCheck> checks =
                await client.RunSelfTestAsync(
                    options.PickupStationId,
                    options.DropStationId);
            string[] lines = WesSelfTestPresentation.ForDisplay(checks)
                .Select(check =>
                    $"{(check.Passed ? "PASS" : check.Retryable ? "RETRY" : "FAIL")}" +
                    $"\t{check.Name}\t{check.Detail}")
                .ToArray();
            string serverInstanceId = checks
                .Select(check => check.ServerInstanceId)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
                ?? "unknown";
            long? sceneValue = checks
                .Select(check => check.SceneGeneration)
                .FirstOrDefault(value => value is not null);
            string sceneGeneration =
                sceneValue?.ToString() ?? "unknown";
            string[] reportLines =
                new[]
                {
                    $"WES console self-test {DateTimeOffset.Now:O}",
                    FormatEndpoint(options),
                    $"ServerInstanceId\t{serverInstanceId}",
                    $"SceneGeneration\t{sceneGeneration}",
                }
                .Concat(lines)
                .ToArray();
            if (!TryWriteReport(
                    fullPath,
                    reportLines,
                    out Exception? writeError))
            {
                WriteStderrFailure(
                    options,
                    fullPath,
                    "自检已完成，但报告写入失败",
                    writeError!);
                Environment.ExitCode = 3;
                return;
            }

            Environment.ExitCode = checks.All(check => check.Passed) ? 0 : 2;
        }
        catch (Exception ex)
        {
            string fallbackPath;
            try
            {
                fallbackPath = Path.GetFullPath(reportPath);
                fallbackPath = ChooseFailureReportPath(fallbackPath);
            }
            catch
            {
                fallbackPath = reportPath;
            }

            string[] failureLines =
            {
                $"WES console self-test {DateTimeOffset.Now:O}",
                FormatEndpoint(options),
                "ServerInstanceId\tunknown",
                "SceneGeneration\tunknown",
                "FAIL\t自检启动",
                $"{ex.GetType().Name}: {ex.Message}",
            };
            bool wroteFallback = TryWriteReport(
                fallbackPath,
                failureLines,
                out Exception? fallbackError);
            WriteStderrFailure(
                options,
                fallbackPath,
                wroteFallback
                    ? "自检执行失败，已写入回退报告"
                    : "自检执行失败且回退报告写入失败",
                wroteFallback ? ex : fallbackError!);
            Environment.ExitCode = 3;
        }
    }

    private static string FormatEndpoint(WesConsoleOptions options) =>
        $"RCS {options.BaseAddress} · TCP {options.TcpEventPort} · " +
        $"UDP {options.UdpObservationPort}";

    private static bool TryWriteReport(
        string path,
        IEnumerable<string> lines,
        out Exception? error)
    {
        string? temporaryPath = null;
        try
        {
            if (Directory.Exists(path))
            {
                throw new IOException("报告目标路径是目录。");
            }

            string directory = Path.GetDirectoryName(path)
                ?? Directory.GetCurrentDirectory();
            temporaryPath = Path.Combine(
                directory,
                $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.None))
            {
                using (var writer = new StreamWriter(
                    stream,
                    Utf8NoBom,
                    bufferSize: 4096,
                    leaveOpen: true))
                {
                    foreach (string line in lines)
                    {
                        writer.WriteLine(line);
                    }

                    writer.Flush();
                }

                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(temporaryPath, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another writer may create the report after the initial
                // directory check. Replace is still atomic and preserves
                // the destination file's metadata.
                File.Replace(
                    temporaryPath,
                    path,
                    destinationBackupFileName: null);
            }

            temporaryPath = null;
            error = null;
            return true;
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or System.Security.SecurityException)
        {
            error = ex;
            return false;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception cleanupException) when (
                    cleanupException is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
                        or System.Security.SecurityException)
                {
                }
            }
        }
    }

    private static string ChooseFailureReportPath(string requestedPath)
    {
        if (!File.Exists(requestedPath) && !Directory.Exists(requestedPath))
        {
            return requestedPath;
        }

        string? directory = Path.GetDirectoryName(requestedPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Directory.GetCurrentDirectory();
        }

        string stem = Path.GetFileNameWithoutExtension(requestedPath);
        string extension = Path.GetExtension(requestedPath);
        return Path.Combine(
            directory,
            $"{stem}.failure-{DateTime.UtcNow:yyyyMMddHHmmssfff}-" +
            $"{Guid.NewGuid():N}{extension}");
    }

    private static void WriteStderrFailure(
        WesConsoleOptions options,
        string reportPath,
        string context,
        Exception exception)
    {
        Console.Error.WriteLine(
            $"{context}：{reportPath}{Environment.NewLine}" +
            $"{FormatEndpoint(options)}{Environment.NewLine}" +
            $"{exception.GetType().Name}: {exception.Message}");
    }

    private static (WesConsoleOptions Options, string? ReportPath) ParseArguments(
        string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        WesConsoleOptions defaults = WesConsoleOptions.Default;
        string? url = null;
        int? tcpPort = null;
        int? udpPort = null;
        string? pickup = null;
        string? drop = null;
        string? reportPath = null;
        bool windowMode = false;
        Uri? parsedBaseAddress = null;
        var seenOptions = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if (!seenOptions.Add(option))
            {
                throw new ArgumentException($"参数 {option} 重复。");
            }

            switch (option)
            {
                case "--url":
                    url = RequireOptionValue(args, ref i, option);
                    if (!Uri.TryCreate(
                            url,
                            UriKind.Absolute,
                            out parsedBaseAddress)
                        || parsedBaseAddress.Scheme is not ("http" or "https"))
                    {
                        throw new ArgumentException(
                            "--url 必须是有效的 HTTP(S) 绝对 URI。");
                    }

                    break;
                case "--tcp":
                    string tcpValue =
                        RequireOptionValue(args, ref i, option);
                    if (!int.TryParse(
                            tcpValue,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out int parsedTcp)
                        || parsedTcp is < 1 or > 65_535)
                    {
                        throw new ArgumentException(
                            "--tcp 必须是 1-65535 的整数。");
                    }

                    tcpPort = parsedTcp;
                    break;
                case "--udp":
                    string udpValue =
                        RequireOptionValue(args, ref i, option);
                    if (!int.TryParse(
                            udpValue,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out int parsedUdp)
                        || parsedUdp is < 1 or > 65_535)
                    {
                        throw new ArgumentException(
                            "--udp 必须是 1-65535 的整数。");
                    }

                    udpPort = parsedUdp;
                    break;
                case "--pickup":
                    pickup = RequireOptionValue(args, ref i, option);
                    break;
                case "--drop":
                    drop = RequireOptionValue(args, ref i, option);
                    break;
                case "--window":
                    windowMode = true;
                    break;
                case "--self-test":
                    if (reportPath is not null)
                    {
                        throw new ArgumentException(
                            "--self-test 与 --report 只能使用一次。");
                    }

                    reportPath = i + 1 < args.Length
                        && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                            ? args[++i]
                            : "wes-console-self-test.txt";
                    if (string.IsNullOrWhiteSpace(reportPath))
                    {
                        throw new ArgumentException(
                            "--self-test 报告路径不能为空。");
                    }

                    break;
                case "--report":
                    if (reportPath is not null)
                    {
                        throw new ArgumentException(
                            "--self-test 与 --report 只能使用一次。");
                    }

                    reportPath = RequireOptionValue(args, ref i, option);
                    break;
                default:
                    throw new ArgumentException(
                        string.IsNullOrWhiteSpace(option)
                            ? "参数不能为空。"
                            : $"未知参数 {option}。");
            }
        }

        if (windowMode && reportPath is not null)
        {
            throw new ArgumentException(
                "--window 不能与 --self-test 或 --report 同时使用。");
        }

        Uri baseAddress = parsedBaseAddress ?? defaults.BaseAddress;
        return (
            new WesConsoleOptions(
                baseAddress,
                tcpPort ?? defaults.TcpEventPort,
                udpPort ?? defaults.UdpObservationPort,
                string.IsNullOrWhiteSpace(pickup)
                    ? defaults.PickupStationId
                    : pickup,
                string.IsNullOrWhiteSpace(drop)
                    ? defaults.DropStationId
                    : drop),
            reportPath);
    }

    private static string RequireOptionValue(
        string[] args,
        ref int index,
        string option)
    {
        if (index + 1 >= args.Length ||
            string.IsNullOrWhiteSpace(args[index + 1]) ||
            args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"参数 {option} 缺少值。");
        }

        return args[++index];
    }

    private static string? TryExtractReportPath(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--report", StringComparison.Ordinal))
            {
                return i + 1 < args.Length &&
                    !string.IsNullOrWhiteSpace(args[i + 1]) &&
                    !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                        ? args[i + 1]
                        : null;
            }

            if (string.Equals(args[i], "--self-test", StringComparison.Ordinal))
            {
                return i + 1 < args.Length &&
                    !string.IsNullOrWhiteSpace(args[i + 1]) &&
                    !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                        ? args[i + 1]
                        : "wes-console-self-test.txt";
            }
        }

        return null;
    }
}
