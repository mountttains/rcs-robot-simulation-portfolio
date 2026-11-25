namespace RobotSim.Core.Robots;

/// <summary>
/// 运行模式。回答「机器人此刻为什么在动/不动」。
/// </summary>
/// <remarks>
/// <para>
/// 这个区分是设计方案 7.2 节对顶部全局条的硬要求：
/// 键盘控制必须能区分模式，否则接入寻路后无法解释「按了为什么不动」。
/// </para>
/// <para>
/// 它描述的是**命令来源**，不是运动状态：<see cref="RobotState.Moving"/> 说「正在走」，
/// 本枚举说「谁让它走的」。两者正交，因此不能合并成一个枚举。
/// </para>
/// </remarks>
public enum RobotOperationMode
{
    /// <summary>手动：命令来自操作员键盘。此模式下的运动不来自规划路径。</summary>
    Manual = 0,

    /// <summary>自动：正在执行一条规划路径，运动由寻路结果驱动。</summary>
    Auto = 1,
}
