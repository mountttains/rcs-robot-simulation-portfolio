using System.Collections.Frozen;
using RobotSim.Core.Map;

namespace RobotSim.Core.Dispatch;

/// <summary>TASK 选定的回流目标格及其可选的站点编号。</summary>
public readonly record struct TaskReturnTarget(
    GridPosition Cell,
    string? StationId = null);

/// <summary>一次回流选址请求。输入均为只读快照，策略不得修改任务或机器人状态。</summary>
public sealed record TaskReturnRequest
{
    private IReadOnlyList<GridPosition> _standbyCells =
        Array.Empty<GridPosition>();
    private FrozenSet<GridPosition> _occupiedCells =
        Array.Empty<GridPosition>().ToFrozenSet();
    private IReadOnlyList<TaskReturnTarget> _chargingStations =
        Array.Empty<TaskReturnTarget>();
    private IReadOnlyList<TaskReturnTarget> _parkingStations =
        Array.Empty<TaskReturnTarget>();

    public TaskReturnRequest(
        GridPosition DropCell,
        IReadOnlyList<GridPosition> StandbyCells,
        IReadOnlySet<GridPosition> OccupiedCells,
        IReadOnlyList<TaskReturnTarget> ChargingStations,
        IReadOnlyList<TaskReturnTarget> ParkingStations)
    {
        this.DropCell = DropCell;
        this.StandbyCells = StandbyCells;
        this.OccupiedCells = OccupiedCells;
        this.ChargingStations = ChargingStations;
        this.ParkingStations = ParkingStations;
    }

    public GridPosition DropCell { get; init; }

    public IReadOnlyList<GridPosition> StandbyCells
    {
        get => _standbyCells;
        init => _standbyCells = value is null
            ? throw new ArgumentNullException(nameof(value))
            : Array.AsReadOnly(value.ToArray());
    }

    public IReadOnlySet<GridPosition> OccupiedCells
    {
        get => _occupiedCells;
        init => _occupiedCells = value is null
            ? throw new ArgumentNullException(nameof(value))
            : value.ToFrozenSet();
    }

    public IReadOnlyList<TaskReturnTarget> ChargingStations
    {
        get => _chargingStations;
        init => _chargingStations = value is null
            ? throw new ArgumentNullException(nameof(value))
            : Array.AsReadOnly(value.ToArray());
    }

    public IReadOnlyList<TaskReturnTarget> ParkingStations
    {
        get => _parkingStations;
        init => _parkingStations = value is null
            ? throw new ArgumentNullException(nameof(value))
            : Array.AsReadOnly(value.ToArray());
    }

    public void Deconstruct(
        out GridPosition DropCell,
        out IReadOnlyList<GridPosition> StandbyCells,
        out IReadOnlySet<GridPosition> OccupiedCells,
        out IReadOnlyList<TaskReturnTarget> ChargingStations,
        out IReadOnlyList<TaskReturnTarget> ParkingStations)
    {
        DropCell = this.DropCell;
        StandbyCells = this.StandbyCells;
        OccupiedCells = this.OccupiedCells;
        ChargingStations = this.ChargingStations;
        ParkingStations = this.ParkingStations;
    }
}

/// <summary>回流/待命选址策略端口。</summary>
public interface ITaskReturnPolicy
{
    /// <summary>返回回流目标；没有可用位置时返回 null，由 TASK 就地收尾。</summary>
    TaskReturnTarget? SelectReturnTarget(TaskReturnRequest request);
}

/// <summary>
/// 暂不执行回流：卸货完成后立即完成任务并释放机器人。
/// </summary>
/// <remarks>
/// 用于当前演示阶段，避免空车为回到待命格再次穿过已经拥堵的窄口。
/// 机器人仍停在卸货服务格，下一次任务会从该实际位置直接重新规划。
/// </remarks>
public sealed class NoReturnTaskReturnPolicy
    : ITaskReturnPolicy,
      ITaskPolicyIdentity
{
    public string PolicyId => nameof(NoReturnTaskReturnPolicy);

    public TaskReturnTarget? SelectReturnTarget(TaskReturnRequest request)
    {
        TaskReturnRequestValidation.Validate(request);
        return null;
    }
}

/// <summary>
/// 默认回流策略：优先固定待命格，其次充电站，最后停车位。
/// </summary>
/// <remarks>
/// 保持改造前的选择结果：待命格优先未被占用的最近格；全部被占用时仍返回最近格排队。
/// 同距离分别按坐标或站点编号稳定定序，不依赖输入集合的偶然遍历顺序。
/// </remarks>
public sealed class DefaultTaskReturnPolicy
    : ITaskReturnPolicy,
      ITaskPolicyIdentity
{
    public string PolicyId => nameof(DefaultTaskReturnPolicy);

    public TaskReturnTarget? SelectReturnTarget(TaskReturnRequest request)
    {
        TaskReturnRequestValidation.Validate(request);

        if (request.StandbyCells.Count > 0)
        {
            IReadOnlyList<GridPosition> free = request.StandbyCells
                .Where(cell => !request.OccupiedCells.Contains(cell))
                .ToArray();
            IReadOnlyList<GridPosition> candidates = free.Count > 0
                ? free
                : request.StandbyCells;

            GridPosition cell = candidates
                .OrderBy(c => ManhattanDistance(c, request.DropCell))
                .ThenBy(c => c.Row)
                .ThenBy(c => c.Column)
                .First();
            return new TaskReturnTarget(cell);
        }

        return NearestStation(request.DropCell, request.ChargingStations)
            ?? NearestStation(request.DropCell, request.ParkingStations);
    }

    private static TaskReturnTarget? NearestStation(
        GridPosition from,
        IReadOnlyList<TaskReturnTarget> stations)
    {
        TaskReturnTarget? best = null;
        long bestDistance = long.MaxValue;
        string? bestStationId = null;

        foreach (TaskReturnTarget station in stations)
        {
            long distance = ManhattanDistance(from, station.Cell);
            string stationId = station.StationId ?? string.Empty;
            bool better = best is null ||
                distance < bestDistance ||
                distance == bestDistance &&
                (string.CompareOrdinal(stationId, bestStationId) < 0 ||
                 string.Equals(
                     stationId,
                     bestStationId,
                     StringComparison.Ordinal) &&
                 (station.Cell.Row < best.Value.Cell.Row ||
                  station.Cell.Row == best.Value.Cell.Row &&
                  station.Cell.Column < best.Value.Cell.Column));
            if (!better)
            {
                continue;
            }

            best = station;
            bestDistance = distance;
            bestStationId = stationId;
        }

        return best;
    }

    private static long ManhattanDistance(
        GridPosition left,
        GridPosition right) =>
        Math.Abs((long)left.Row - right.Row) +
        Math.Abs((long)left.Column - right.Column);
}

internal static class TaskReturnRequestValidation
{
    public static void Validate(TaskReturnRequest? request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.StandbyCells);
        ArgumentNullException.ThrowIfNull(request.OccupiedCells);
        ArgumentNullException.ThrowIfNull(request.ChargingStations);
        ArgumentNullException.ThrowIfNull(request.ParkingStations);
        ValidateCell(request.DropCell, nameof(request));

        var standbyCells = new HashSet<GridPosition>();
        for (int index = 0; index < request.StandbyCells.Count; index++)
        {
            GridPosition cell = request.StandbyCells[index];
            ValidateCell(cell, nameof(request));
            if (!standbyCells.Add(cell))
            {
                throw new ArgumentException(
                    $"待命格[{index}]重复：({cell.Row}, {cell.Column})。",
                    nameof(request));
            }
        }

        foreach (GridPosition cell in request.OccupiedCells)
        {
            ValidateCell(cell, nameof(request));
        }

        ValidateStations(request.ChargingStations, nameof(request));
        ValidateStations(request.ParkingStations, nameof(request));
        HashSet<string> chargingIds = request.ChargingStations
            .Select(station => station.StationId!)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<GridPosition> chargingCells = request.ChargingStations
            .Select(station => station.Cell)
            .ToHashSet();
        if (request.ParkingStations.Any(station =>
                chargingIds.Contains(station.StationId!)))
        {
            throw new ArgumentException(
                "充电站与停车位的站点编号不得重复。",
                nameof(request));
        }

        if (request.ParkingStations.Any(station =>
                chargingCells.Contains(station.Cell)))
        {
            throw new ArgumentException(
                "充电站与停车位的目标格不得重复。",
                nameof(request));
        }
    }

    private static void ValidateStations(
        IReadOnlyList<TaskReturnTarget> stations,
        string parameterName)
    {
        var stationIds = new HashSet<string>(StringComparer.Ordinal);
        var cells = new HashSet<GridPosition>();
        for (int index = 0; index < stations.Count; index++)
        {
            TaskReturnTarget station = stations[index];
            ValidateCell(station.Cell, parameterName);
            if (station.StationId is not { } stationId ||
                !TaskPolicyRequestValidation.IsIdentifier(stationId))
            {
                throw new ArgumentException(
                    $"站点[{index}]必须提供非空、最多 128 字符且不含控制字符的编号。",
                    parameterName);
            }

            if (!stationIds.Add(stationId))
            {
                throw new ArgumentException(
                    $"站点[{index}]的编号重复：{stationId}。",
                    parameterName);
            }

            if (!cells.Add(station.Cell))
            {
                throw new ArgumentException(
                    $"站点[{index}]的目标格重复。",
                    parameterName);
            }
        }
    }

    private static void ValidateCell(
        GridPosition cell,
        string parameterName)
    {
        if (cell.Row < 0 || cell.Column < 0)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                cell,
                "回流选址格坐标不能为负。");
        }
    }
}
