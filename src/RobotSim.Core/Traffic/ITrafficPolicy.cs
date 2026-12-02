using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 交通控制决策端口。仿真引擎只消费申请、释放、持有视图与死锁环，
/// 不再把某种预约粒度写死为唯一实现。
/// </summary>
public interface ITrafficPolicy
{
    GridReservationTable Table { get; }

    int HoldingCount { get; }

    ReservationResult TryReserve(string robotId, IReadOnlyList<GridPosition> segment);

    ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation);

    bool Release(string robotId);

    IReadOnlyList<GridPosition> GetHeldCells(string robotId);

    IReadOnlyList<GridPosition> GetHeldCellsCopy(string robotId);

    bool RequiresExclusiveReservation(GridPosition cell);

    IReadOnlyList<string> FindDeadlockCycle();

    void Reset();
}
