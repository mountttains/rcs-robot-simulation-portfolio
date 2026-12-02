using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>ADR-0005 T8 的有限执行一致性实验。</summary>
public class ExecutionConsistencyExperimentTests
{
    [Theory]
    [MemberData(nameof(Routes))]
    public void SegmentExecutor_And_RouteCommandBuilder_HaveEquivalentActionOrderAndEndPose(
        string name,
        GridPosition[] route,
        double initialHeadingRadians)
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        WorldPosition startCenter = map.GetCellCenter(route[0]);
        var startPose = new Pose2D(
            startCenter.XMeters,
            startCenter.YMeters,
            initialHeadingRadians);
        IReadOnlyList<PlannedCommand> reference =
            RouteCommandBuilder.Build(map, startPose, route);
        (List<RobotCommand> segmentCommands, Pose2D segmentEndPose) =
            ExecuteWithProductionPlanner(map, startPose, route);

        string[] referenceSequence = CollapseCommands(
            reference.Select(command => command.Command));
        string[] segmentSequence = CollapseCommands(segmentCommands);

        Assert.Equal(referenceSequence, segmentSequence);
        Pose2D expectedPose = reference.Count > 0
            ? reference[^1].ExpectedPoseAfter
            : startPose;
        Assert.Equal(expectedPose.XMeters, segmentEndPose.XMeters, precision: 9);
        Assert.Equal(expectedPose.YMeters, segmentEndPose.YMeters, precision: 9);
        Assert.Equal(
            Pose2D.NormalizeRadians(expectedPose.ThetaRadians),
            Pose2D.NormalizeRadians(segmentEndPose.ThetaRadians),
            precision: 9);

        Console.WriteLine(
            $"[EXEC-CONSISTENCY] name={name} order={string.Join(' ', referenceSequence)}");
    }

    public static IEnumerable<object[]> Routes()
    {
        GridPosition[] lShape =
        {
            new(5, 5), new(5, 6), new(5, 7), new(5, 8),
            new(6, 8), new(7, 8),
        };
        yield return new object[] { "east-then-south", lShape, 0.0 };
        yield return new object[]
        {
            "initial-heading-north",
            new[]
            {
                new GridPosition(10, 10),
                new GridPosition(10, 11),
                new GridPosition(10, 12),
            },
            3.0 * Math.PI / 2.0,
        };
        yield return new object[]
        {
            "west-turn",
            new[]
            {
                new GridPosition(7, 7),
                new GridPosition(7, 6),
                new GridPosition(7, 5),
            },
            0.0,
        };
    }

    private static (List<RobotCommand> Commands, Pose2D EndPose)
        ExecuteWithProductionPlanner(
            GridMap map,
            Pose2D startPose,
            IReadOnlyList<GridPosition> route)
    {
        var planner = new DefaultPathExecutionPlanner();
        Pose2D pose = startPose;
        int index = 0;
        var commands = new List<RobotCommand>();
        while (index < route.Count - 1)
        {
            ExecutionSegmentPlan segment = planner.PlanSegment(route, index);
            while (true)
            {
                ExecutionCommandPlan planned = planner.PlanNextCommand(
                    map,
                    pose,
                    route,
                    index,
                    segment.EndIndex);
                commands.Add(planned.Command);
                if (planned.NeedsTurn)
                {
                    var turn = (RobotCommand.Turn)planned.Command;
                    pose = pose with
                    {
                        ThetaRadians = Pose2D.NormalizeRadians(
                            pose.ThetaRadians
                            + (turn.AngleDegrees * Math.PI / 180.0)),
                    };
                    continue;
                }

                var move = (RobotCommand.Move)planned.Command;
                pose = pose.Advance(move.DistanceMeters);
                index = segment.EndIndex;
                break;
            }
        }

        return (commands, pose);
    }

    private static string[] CollapseCommands(IEnumerable<RobotCommand> commands)
    {
        var collapsed = new List<string>();
        foreach (RobotCommand command in commands)
        {
            string symbol = command switch
            {
                RobotCommand.Move => "Move",
                RobotCommand.Turn => "Turn",
                RobotCommand.ReadStatus => "Status",
                _ => throw new ArgumentOutOfRangeException(nameof(command)),
            };
            if (collapsed.Count == 0 || collapsed[^1] != symbol)
            {
                collapsed.Add(symbol);
            }
        }

        return collapsed.ToArray();
    }
}
