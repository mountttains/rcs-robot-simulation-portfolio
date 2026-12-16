using RobotSim.Core.Map;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public sealed class DemandAwareReservationWindowPolicyTests
{
    private static readonly GridPosition[] StraightRoute =
        Enumerable.Range(0, 7)
            .Select(column => new GridPosition(5, column))
            .ToArray();

    [Fact]
    public void ClearStraight_ExtendsOnlyThroughUndemandedCells()
    {
        RollingReservationWindow window =
            DemandAwareReservationWindowPolicy.Resolve(
                enabled: true,
                baseWindowCells: 1,
                baseMaxReservationCells: 2,
                StraightRoute,
                startIndex: 0,
                new HashSet<GridPosition>(),
                new HashSet<GridPosition>());

        Assert.Equal(6, window.WindowCells);
        Assert.Equal(7, window.MaxReservationCells);
    }

    [Fact]
    public void OtherRouteDemand_StopsBeforeDemandedCell()
    {
        GridPosition demand = StraightRoute[4];

        RollingReservationWindow window =
            DemandAwareReservationWindowPolicy.Resolve(
                enabled: true,
                baseWindowCells: 1,
                baseMaxReservationCells: 2,
                StraightRoute,
                startIndex: 0,
                new HashSet<GridPosition>(),
                new HashSet<GridPosition> { demand });

        Assert.Equal(3, window.WindowCells);
        Assert.Equal(4, window.MaxReservationCells);
        Assert.Equal(StraightRoute[3], StraightRoute[window.WindowCells]);
        Assert.DoesNotContain(
            demand,
            StraightRoute.Take(window.MaxReservationCells));
    }

    [Fact]
    public void ProtectedCellAndTurn_AreHardExtensionBoundaries()
    {
        RollingReservationWindow protectedStop =
            DemandAwareReservationWindowPolicy.Resolve(
                enabled: true,
                1,
                2,
                StraightRoute,
                0,
                new HashSet<GridPosition> { StraightRoute[3] },
                new HashSet<GridPosition>());
        GridPosition[] turnRoute =
        {
            new(5, 0),
            new(5, 1),
            new(5, 2),
            new(6, 2),
            new(6, 3),
        };
        RollingReservationWindow turnStop =
            DemandAwareReservationWindowPolicy.Resolve(
                enabled: true,
                1,
                2,
                turnRoute,
                0,
                new HashSet<GridPosition>(),
                new HashSet<GridPosition>());

        Assert.Equal(2, protectedStop.WindowCells);
        Assert.Equal(2, turnStop.WindowCells);
    }

    [Fact]
    public void DisabledOrNoBaseWindow_PreservesLegacyWindow()
    {
        RollingReservationWindow disabled =
            DemandAwareReservationWindowPolicy.Resolve(
                enabled: false,
                1,
                2,
                StraightRoute,
                0,
                new HashSet<GridPosition>(),
                new HashSet<GridPosition>());
        RollingReservationWindow noWindow =
            DemandAwareReservationWindowPolicy.Resolve(
                enabled: true,
                0,
                0,
                StraightRoute,
                0,
                new HashSet<GridPosition>(),
                new HashSet<GridPosition>());

        Assert.Equal(new RollingReservationWindow(1, 2), disabled);
        Assert.Equal(new RollingReservationWindow(0, 0), noWindow);
    }
}
