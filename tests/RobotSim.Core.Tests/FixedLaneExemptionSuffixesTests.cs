using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FixedLaneExemptionSuffixesTests
{
    [Fact]
    public void Enumerate_FromLateralPreEntry_FindsBoundedSidesAndLengths()
    {
        MapTrafficLayout layout = CreateLayout();

        IReadOnlyList<FixedLaneExemptionSuffix> suffixes =
            FixedLaneExemptionSuffixes.Enumerate(
                layout,
                new GridPosition(3, 1),
                maxConsecutiveReverseCells: 2);

        Assert.Equal(4, suffixes.Count);
        Assert.All(
            suffixes,
            suffix =>
            {
                Assert.Equal("main", suffix.LaneId);
                Assert.Equal(-1, suffix.ExemptDirection);
                Assert.Equal(
                    new GridPosition(3, 1),
                    suffix.PreEntryCell);
                Assert.Equal(
                    new GridPosition(3, 2),
                    suffix.Cells[1]);
                Assert.InRange(suffix.ReverseCellCount, 1, 2);
                Assert.Equal(
                    suffix.ReverseCellCount + 3,
                    suffix.Cells.Count);
            });
        Assert.Equal(
            new[] { 1, 1, 2, 2 },
            suffixes.Select(suffix =>
                suffix.ReverseCellCount).ToArray());
        Assert.Contains(
            suffixes,
            suffix =>
                suffix.Cells.SequenceEqual(new[]
                {
                    new GridPosition(3, 1),
                    new GridPosition(3, 2),
                    new GridPosition(2, 2),
                    new GridPosition(2, 1),
                }));
        Assert.Contains(
            suffixes,
            suffix =>
                suffix.Cells.SequenceEqual(new[]
                {
                    new GridPosition(3, 1),
                    new GridPosition(3, 2),
                    new GridPosition(2, 2),
                    new GridPosition(1, 2),
                    new GridPosition(1, 3),
                }));
    }

    [Fact]
    public void Enumerate_AllCandidatesPassGateEligibility()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        GridPosition current = new(3, 1);

        foreach (FixedLaneExemptionSuffix suffix in
                 FixedLaneExemptionSuffixes.Enumerate(
                     layout,
                     current,
                     gate.MaxConsecutiveReverseCells))
        {
            Assert.Equal(
                FixedLaneExemptionGrantStatus.Granted,
                gate.EvaluateRouteEligibility(
                    new FixedLaneExemptionRequest(
                        "R01",
                        suffix.LaneId,
                        current,
                        suffix.Cells)));
        }
    }

    [Fact]
    public void Enumerate_NotAtLateralEntry_ReturnsEmpty()
    {
        MapTrafficLayout layout = CreateLayout();

        Assert.Empty(
            FixedLaneExemptionSuffixes.Enumerate(
                layout,
                new GridPosition(3, 4),
                maxConsecutiveReverseCells: 2));
        Assert.Empty(
            FixedLaneExemptionSuffixes.Enumerate(
                layout,
                new GridPosition(3, 2),
                maxConsecutiveReverseCells: 2));
    }

    private static MapTrafficLayout CreateLayout() =>
        new(
            new GridMap(10, 6, 1.0),
            new[]
            {
                new FixedTrafficLane(
                    "main",
                    FixedTrafficLaneAxis.Column,
                    coordinate: 2,
                    minimum: 1,
                    maximum: 8,
                    direction: 1),
            },
            Array.Empty<TrafficCrossingResource>());
}
