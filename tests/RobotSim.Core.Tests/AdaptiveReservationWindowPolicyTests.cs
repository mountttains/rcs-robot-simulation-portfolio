using RobotSim.Core.Map;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public sealed class AdaptiveReservationWindowPolicyTests
{
    [Fact]
    public void Disabled_ReturnsExistingSingleStepWindowAndCap()
    {
        RollingReservationWindow window =
            AdaptiveReservationWindowPolicy.Resolve(
                enabled: false,
                baseWindowCells: 1,
                baseMaxReservationCells: 2,
                adaptiveMaxReservationCells: 6,
                bufferCells: 1,
                speedMps: 3.0,
                accelerationMps2: 2.0,
                cellSizeMeters: 1.0,
                StraightRoute(),
                startIndex: 0,
                protectedCells: null,
                CreateLayout());

        Assert.Equal(
            new RollingReservationWindow(1, 2),
            window);
    }

    [Fact]
    public void Enabled_ExtendsByBrakingDistanceInsideFixedLaneOnly()
    {
        GridPosition[] route = StraightRoute();

        RollingReservationWindow window =
            AdaptiveReservationWindowPolicy.Resolve(
                enabled: true,
                baseWindowCells: 1,
                baseMaxReservationCells: 2,
                adaptiveMaxReservationCells: 6,
                bufferCells: 1,
                speedMps: 3.5,
                accelerationMps2: 2.0,
                cellSizeMeters: 1.0,
                route,
                startIndex: 0,
                protectedCells: null,
                CreateLayout());

        // ceil((3.5² / 4) / 1) + 1 = ceil(3.0625) + 1 = 5 步，
        // 加当前格共 6 格；不会超过配置总上限。
        Assert.Equal(
            new RollingReservationWindow(5, 6),
            window);
    }

    [Fact]
    public void ProtectedControlResource_CutsWindowBeforeEntry()
    {
        GridPosition[] route = StraightRoute();
        var protectedCells =
            new HashSet<GridPosition>
            {
                new GridPosition(3, 2),
            };

        RollingReservationWindow window =
            AdaptiveReservationWindowPolicy.Resolve(
                enabled: true,
                baseWindowCells: 1,
                baseMaxReservationCells: 2,
                adaptiveMaxReservationCells: 6,
                bufferCells: 2,
                speedMps: 4.0,
                accelerationMps2: 2.0,
                cellSizeMeters: 1.0,
                route,
                startIndex: 0,
                protectedCells,
                CreateLayout());

        Assert.Equal(
            new RollingReservationWindow(2, 6),
            window);
    }

    [Fact]
    public void NoFixedLane_FallsBackToSingleStepWindow()
    {
        GridPosition[] route = StraightRoute();

        Assert.Equal(
            new RollingReservationWindow(1, 2),
            AdaptiveReservationWindowPolicy.Resolve(
                enabled: true,
                baseWindowCells: 1,
                baseMaxReservationCells: 2,
                adaptiveMaxReservationCells: 6,
                bufferCells: 1,
                speedMps: 4.0,
                accelerationMps2: 2.0,
                cellSizeMeters: 1.0,
                route,
                startIndex: 0,
                protectedCells: null,
                fixedLaneLayout: null));
    }

    [Fact]
    public void TurnEndsFixedStraightExtension()
    {
        GridPosition[] route =
        {
            new(0, 2),
            new(1, 2),
            new(2, 2),
            new(2, 3),
            new(2, 4),
        };
        MapTrafficLayout layout = CreateLayout();

        RollingReservationWindow window =
            AdaptiveReservationWindowPolicy.Resolve(
                enabled: true,
                baseWindowCells: 1,
                baseMaxReservationCells: 2,
                adaptiveMaxReservationCells: 6,
                bufferCells: 2,
                speedMps: 5.0,
                accelerationMps2: 2.0,
                cellSizeMeters: 1.0,
                route,
                startIndex: 0,
                protectedCells: null,
                layout);

        Assert.Equal(
            new RollingReservationWindow(2, 6),
            window);
    }

    private static GridPosition[] StraightRoute() =>
        Enumerable.Range(0, 9)
            .Select(row => new GridPosition(row, 2))
            .ToArray();

    private static MapTrafficLayout CreateLayout() =>
        new(
            new GridMap(10, 5, 1.0),
            new[]
            {
                new FixedTrafficLane(
                    "main",
                    FixedTrafficLaneAxis.Column,
                    coordinate: 2,
                    minimum: 0,
                    maximum: 9,
                    direction: 1),
            },
            Array.Empty<TrafficCrossingResource>());
}
