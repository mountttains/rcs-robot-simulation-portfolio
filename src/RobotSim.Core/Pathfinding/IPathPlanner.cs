using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>一次路径规划请求。地图是几何真值，其余字段描述本次决策上下文。</summary>
/// <param name="InitialHeadingRadians">
/// 机器人当前朝向。null 表示忽略起始朝向；非网格方向时首个路径段按一次转向计。
/// </param>
/// <param name="BlockedCells">硬冲突格，例如被其他机器人当前独占的资源。</param>
/// <param name="CellPenalties">软代价增量，例如拥堵、等待倾向或区域权重。</param>
/// <param name="Motion">
/// 用于估计执行时间并按角速度折算转向权重的运动参数；null 时不做时间估计，
/// 转向权重退回确定性默认值。
/// </param>
/// <param name="CostWeights">
/// 转向与贴边代价权重；null 时有运动参数则按运动时间折算，否则使用默认代价模型。
/// </param>
public sealed record PathPlanningRequest(
    GridMap Map,
    GridPosition Start,
    GridPosition Goal,
    double? InitialHeadingRadians = null,
    IReadOnlySet<GridPosition>? BlockedCells = null,
    IReadOnlyDictionary<GridPosition, int>? CellPenalties = null,
    PathMotionParameters? Motion = null,
    PathCostModel.PathCostWeights? CostWeights = null,
    IReadOnlySet<(
        GridPosition From,
        GridPosition To)>? ForbiddenTransitions = null,
    IReadOnlyDictionary<
        GridPosition,
        IReadOnlyList<PathMacroTransition>>? MacroTransitions = null);

/// <summary>
/// 一次显式多格转移。Cells 含起终点与全部中间格；搜索使用与普通步相同的
/// 步数、转向、贴边和动态格代价，不得借宏转移跳过目标函数。
/// </summary>
public sealed record PathMacroTransition
{
    public PathMacroTransition(
        GridPosition from,
        GridPosition to,
        IEnumerable<GridPosition> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        GridPosition[] snapshot = cells.ToArray();
        if (snapshot.Length < 2
            || snapshot[0] != from
            || snapshot[^1] != to)
        {
            throw new ArgumentException(
                "路径宏转移必须包含起终点及至少一个中间移动。");
        }
        for (int index = 1; index < snapshot.Length; index++)
        {
            GridPosition previous = snapshot[index - 1];
            GridPosition current = snapshot[index];
            if (Math.Abs(current.Row - previous.Row)
                + Math.Abs(current.Column - previous.Column) != 1)
            {
                throw new ArgumentException(
                    "路径宏转移的格序列必须保持四邻接连续。");
            }
        }
        From = from;
        To = to;
        Cells = Array.AsReadOnly(snapshot);
    }

    public GridPosition From { get; }

    public GridPosition To { get; }

    public IReadOnlyList<GridPosition> Cells { get; }
}

/// <summary>路径执行时间估计所需的机器人运动参数。</summary>
public readonly record struct PathMotionParameters(
    double MaxSpeedMps,
    double AccelerationMps2,
    double AngularSpeedDegPerSec);

/// <summary>
/// 路径规划决策端口。仿真引擎只依赖该契约，不再把具体算法写死在推进逻辑中。
/// 外部实现通过 <see cref="PathResult.CreateSuccess"/> 和
/// <see cref="PathResult.CreateFailure"/> 构造返回值。
/// </summary>
public interface IPathPlanner
{
    /// <summary>当前实现的稳定算法标识，供日志与实验追溯使用。</summary>
    string AlgorithmId { get; }

    /// <summary>按完整决策上下文规划一条四邻接格路径。</summary>
    PathResult Plan(PathPlanningRequest request);
}

/// <summary>直接实现路径规划端口的 A* 适配器，不经过算法枚举分派。</summary>
public sealed class AStarPathPlanner : IPathPlanner
{
    public string AlgorithmId => "AStar";

    public PathResult Plan(PathPlanningRequest request) =>
        AStarPathfinder.FindPath(request);
}

/// <summary>直接实现路径规划端口的 Dijkstra 适配器，不经过算法枚举分派。</summary>
public sealed class DijkstraPathPlanner : IPathPlanner
{
    public string AlgorithmId => "Dijkstra";

    public PathResult Plan(PathPlanningRequest request) =>
        DijkstraPathfinder.FindPath(request);
}

/// <summary>把现有静态 <see cref="Pathfinder"/> 适配为可注入规划端口。</summary>
public sealed class PathfinderPlanner : IPathPlanner
{
    public PathfinderPlanner(PathfindingAlgorithm algorithm = PathfindingAlgorithm.AStar)
    {
        if (!Enum.IsDefined(algorithm))
        {
            throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "未知的寻路算法。");
        }

        Algorithm = algorithm;
    }

    public PathfindingAlgorithm Algorithm { get; }

    public string AlgorithmId => Algorithm.ToString();

    public PathResult Plan(PathPlanningRequest request) =>
        Pathfinder.FindPath(request, Algorithm);
}
