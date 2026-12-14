using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0006 当前可实施的非环永久阻塞恢复失败探针。</summary>
public class DeadlockRecoveryExperimentTests
{
    [Fact]
    public void StationaryBlocker_ConvergesToLocalFailureAndReleasesCorridor()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        AddRobot(fleet, map, "R01", new GridPosition(24, 9));
        AddRobot(fleet, map, "R02", new GridPosition(24, 6));
        fleet.SetGoal("R01", new GridPosition(24, 9));
        fleet.SetGoal("R02", new GridPosition(24, 20));

        int failedTick = -1;
        for (int tick = 0; tick < FleetSimulation.BlockedStallTicks + 30; tick++)
        {
            fleet.Step();
            AgvSnapshot r02 = fleet.GetSnapshot().Robots
                .First(robot => robot.RobotId == "R02");
            if (r02.State == DispatchState.DeadlockRecoveryFailed)
            {
                failedTick = tick + 1;
                break;
            }
        }

        Assert.True(failedTick > 0, "阻塞方在阈值窗口内未进入显式失败态。");
        AgvSnapshot failed = fleet.GetSnapshot().Robots
            .First(robot => robot.RobotId == "R02");
        AgvSnapshot blocker = fleet.GetSnapshot().Robots
            .First(robot => robot.RobotId == "R01");
        Assert.Equal(DispatchState.DeadlockRecoveryFailed, failed.State);
        Assert.Null(failed.WaitingForRobotId);
        Assert.Equal(failed.Cell, Assert.Single(failed.ReservedPath ?? Array.Empty<GridPosition>()));
        Assert.NotEqual(DispatchState.DeadlockRecoveryFailed, blocker.State);

        Console.WriteLine(
            $"[DEADLOCK-EXP] scenario=stationary-blocker failedTick={failedTick} " +
            $"simSeconds={failedTick * 0.05:0.00} reservedCells=" +
            $"{failed.ReservedPath?.Count ?? 0} recoveryAttemptsLimit={FleetSimulation.MaxRecoveryAttempts}");
    }

    private static void AddRobot(
        FleetSimulation fleet,
        GridMap map,
        string id,
        GridPosition cell)
    {
        WorldPosition center = map.GetCellCenter(cell);
        fleet.AddRobot(new AgvRobot(
            id,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
    }
}
