using RobotSim.WinForms.Forms;

namespace RobotSim.WinForms;

/// <summary>应用程序入口。</summary>
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // 由 csproj 的 ApplicationHighDpiMode 生成，统一设置 DPI、字体与默认绘制行为。
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
