using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Sites;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.WinForms.Forms;

namespace RobotSim.WinForms;

/// <summary>应用程序入口。</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // 由 csproj 的 ApplicationHighDpiMode 生成，统一设置 DPI、字体与默认绘制行为。
        ApplicationConfiguration.Initialize();

        // 可选的启动场地：--venue <id>，用于评审时逐张截图比对。
        // 不给参数时用内置次序的第一个场地。非法 id 回落到第一个，不报错——
        // 启动参数属于便捷入口，不该因为它写错就把程序挡在门外。
        string? venueId = ParseVenueId(args);
        ShowcaseVenue venue = venueId is null
            ? ShowcaseVenue.Default
            : ShowcaseVenue.FindByIdOrFirst(venueId);

        // 可选的启动视图：--view <monitor|tasks|stats|wes|settings>。
        // 主要给截图工具用：模拟点击在不同窗口状态下容易落空，
        // 而「截图拍到的是哪一页」必须可靠，否则会对着错页面做评审。
        int? view = ParseViewIndex(args);
        bool requireInitialMapImport = view is null;
        int? wesLoopbackPort = ParseWesLoopbackPort(args);
        int? uiBlockOnStartMs = ParseUiBlockOnStartMs(args);
        GridPosition? manualDirectCell = ParseManualDirectCell(args);
        int? wesTcpEventPort = ParsePortOption(args, "--wes-tcp-events");
        int? wesUdpObservationPort = ParsePortOption(args, "--wes-udp-observations");
        bool testRejectDevice = HasFlag(args, "--test-device-reject");
        DeviceCommandAcceptance? testDeviceFailure =
            ParseDeviceFailure(args);
        if (testDeviceFailure is null && testRejectDevice)
        {
            testDeviceFailure = DeviceCommandAcceptance.Rejected;
        }

        long? testDeviceFailureCount =
            ParseDeviceFailureCount(args);
        bool testInvariantFault = HasFlag(args, "--test-invariant-fault");
        bool enableDynamicTrafficBatchGray =
            DynamicTrafficBatchGrayRollout.IsEnabledByArguments(args);
        bool enableDynamicTrafficBatchFortyRobotGray =
            DynamicTrafficBatchGrayRollout
                .IsFortyRobotEnabledByArguments(args);
        bool enableLeafWaiterShrink =
            DynamicTrafficBatchGrayRollout
                .IsLeafWaiterShrinkEnabledByArguments(args);

        Application.Run(new MainForm(
            venue,
            view,
            wesLoopbackPort,
            uiBlockOnStartMs,
            manualDirectCell,
            wesTcpEventPort,
            wesUdpObservationPort,
            testRejectDevice,
            testInvariantFault,
            testDeviceFailure,
            testDeviceFailureCount,
            requireInitialMapImport,
            enableDynamicTrafficBatchGray,
            enableDynamicTrafficBatchFortyRobotGray,
            enableLeafWaiterShrink));
    }

    private static string? ParseVenueId(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--venue", StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>解析 <c>--view</c> 参数为视图索引，非法或未给时返回 null。</summary>
    private static int? ParseViewIndex(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (!string.Equals(args[i], "--view", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return args[i + 1].ToLowerInvariant() switch
            {
                "monitor" => 0,
                "tasks" => 1,
                "stats" => 2,
                "wes" => 3,
                "settings" => 4,
                _ => null,
            };
        }

        return null;
    }

    /// <summary>解析 <c>--wes-loopback [port]</c>；未给端口时使用 5199。</summary>
    private static int? ParseWesLoopbackPort(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!string.Equals(
                    args[i],
                    "--wes-loopback",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (i + 1 < args.Length
                && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                && int.TryParse(args[i + 1], out int port)
                && port is > 0 and <= 65535)
            {
                return port;
            }

            return 5199;
        }

        return null;
    }

    /// <summary>Debug 窗口验证专用：开始运行后阻塞 UI 线程指定毫秒。</summary>
    private static int? ParseUiBlockOnStartMs(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(
                    args[i],
                    "--test-ui-block-on-start-ms",
                    StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out int milliseconds)
                && milliseconds is >= 0 and <= 10_000)
            {
                return milliseconds;
            }
        }

        return null;
    }

    private static GridPosition? ParseManualDirectCell(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (!string.Equals(
                    args[i],
                    "--test-manual-direct-cell",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] parts = args[i + 1].Split(',');
            if (parts.Length == 2
                && int.TryParse(parts[0], out int row)
                && int.TryParse(parts[1], out int column))
            {
                return new GridPosition(row, column);
            }
        }

        return null;
    }

    private static DeviceCommandAcceptance? ParseDeviceFailure(
        string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (!string.Equals(
                    args[i],
                    "--test-device-failure",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return args[i + 1].ToLowerInvariant() switch
            {
                "rejected" or "reject" =>
                    DeviceCommandAcceptance.Rejected,
                "timedout" or "timeout" =>
                    DeviceCommandAcceptance.TimedOut,
                "disconnected" or "disconnect" =>
                    DeviceCommandAcceptance.Disconnected,
                "unresponsive" =>
                    DeviceCommandAcceptance.Unresponsive,
                _ => null,
            };
        }

        return null;
    }

    private static long? ParseDeviceFailureCount(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(
                    args[i],
                    "--test-device-failure-count",
                    StringComparison.OrdinalIgnoreCase)
                && long.TryParse(args[i + 1], out long count)
                && count is >= 0 and <= 1_000_000)
            {
                return count;
            }
        }

        return null;
    }

    private static int? ParsePortOption(string[] args, string option)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], option, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out int port)
                && port is > 0 and <= 65535)
            {
                return port;
            }
        }

        return null;
    }

    private static bool HasFlag(string[] args, string option) =>
        args.Any(argument =>
            string.Equals(argument, option, StringComparison.OrdinalIgnoreCase));
}
