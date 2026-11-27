using RobotSim.Core.Sites;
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
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(venueId);

        // 可选的启动视图：--view <monitor|tasks|stats|settings>。
        // 主要给截图工具用：模拟点击在不同窗口状态下容易落空，
        // 而「截图拍到的是哪一页」必须可靠，否则会对着错页面做评审。
        int? view = ParseViewIndex(args);

        Application.Run(new MainForm(venue, view));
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
                "settings" => 3,
                _ => null,
            };
        }

        return null;
    }
}
