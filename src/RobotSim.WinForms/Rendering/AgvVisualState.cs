namespace RobotSim.WinForms.Rendering;

/// <summary>
/// 机器人在地图上的视觉状态。四种取值对应四种颜色，是绘制层的唯一状态口径。
/// </summary>
/// <remarks>
/// <para>
/// **为什么不直接用 <c>DispatchState</c>**：调度状态有七种（含「申请预约」「已到达」等），
/// 而地图上能被人一眼区分的颜色最多四个。更重要的是，「任务占用」与「站点作业」不是调度概念，
/// 它们是<b>任务</b>的状态（<c>TaskState.ToDrop</c> / <c>TaskState.Dropping</c>）。
/// 硬拿调度状态上色永远分不出这两者，因此这里引入一个专供绘制的合并口径。
/// </para>
/// <para>
/// 合并规则由调用方（<c>MainForm</c>）决定，本层只负责「用哪个颜色画」。
/// 把映射放进 Core 会让仿真层承担展示知识；放进渲染器又会让它依赖任务状态机。
/// </para>
/// </remarks>
internal enum AgvVisualState
{
    /// <summary>空闲：没有在身任务。蓝色。</summary>
    Idle = 0,

    /// <summary>
    /// 有任务：在途、等待预约、等待让行或回流中。绿色。
    /// </summary>
    /// <remarks>
    /// 绿色只表示机器人仍被一个未终结任务占用，不承诺这一帧正在位移。
    /// 排队等待和交通让行同样属于任务执行过程。
    /// </remarks>
    TaskActive = 1,

    /// <summary>卸货：正在格口倾倒。黄色。</summary>
    Dropping = 2,

    /// <summary>死锁：检测到等待环、正在退让或退让失败。红色。</summary>
    Deadlocked = 3,
}
