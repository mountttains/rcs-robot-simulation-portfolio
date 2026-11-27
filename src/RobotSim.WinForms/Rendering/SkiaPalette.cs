using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// System.Drawing 与 SkiaSharp 的颜色桥接。
/// </summary>
/// <remarks>
/// 存在的理由是配色只有一个来源：主题在 <c>Controls/UiTheme</c> 里用 <see cref="Color"/> 定义，
/// 而渲染器全部收 <see cref="SKColor"/>。若各处自己写 <c>new SKColor(r,g,b)</c>，
/// 换主题就会漏掉某个渲染器，界面出现两种橙色。
/// </remarks>
internal static class SkiaPalette
{
    /// <summary>把 GDI+ 颜色转成 Skia 颜色，含 alpha。</summary>
    public static SKColor Of(Color color) => new(color.R, color.G, color.B, color.A);
}
