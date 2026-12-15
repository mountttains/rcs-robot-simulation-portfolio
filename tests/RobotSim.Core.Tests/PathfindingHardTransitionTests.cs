using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Tests;

public sealed class PathfindingHardTransitionTests
{
    [Fact]
    public void AStarAndDijkstra_RespectForbiddenDirectedTransitions()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        GridPosition start = new(20, 2);
        GridPosition goal = new(20, 5);
        var forbidden = new HashSet<(
            GridPosition From,
            GridPosition To)>
        {
            (new GridPosition(20, 2), new GridPosition(20, 3)),
            (new GridPosition(20, 3), new GridPosition(20, 4)),
            (new GridPosition(20, 4), new GridPosition(20, 5)),
        };
        var request = new PathPlanningRequest(
            map,
            start,
            goal,
            ForbiddenTransitions: forbidden);

        foreach (IPathPlanner planner in new IPathPlanner[]
        {
            new AStarPathPlanner(),
            new DijkstraPathPlanner(),
        })
        {
            PathResult result = planner.Plan(request);

            Assert.True(result.Success);
            Assert.True(result.Cells!.Count > 4);
            for (int index = 1;
                 index < result.Cells.Count;
                 index++)
            {
                Assert.DoesNotContain(
                    (
                        result.Cells[index - 1],
                        result.Cells[index]),
                    forbidden);
            }
        }
    }
}
