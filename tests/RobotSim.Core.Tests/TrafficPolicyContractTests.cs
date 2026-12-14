using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class TrafficPolicyContractTests
{
    [Fact]
    public void ITrafficPolicy_PreservesAtomicReservationAndReadOnlyViews()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        ITrafficPolicy policy = new TrafficController(new IntersectionMap(map));
        var firstSegment = new List<GridPosition>
        {
            new(5, 5),
            new(5, 6),
        };
        long revisionBefore = policy.Revision;

        ReservationResult granted = policy.TryReserve("R01", firstSegment);

        Assert.True(granted.IsGranted);
        Assert.Equal(firstSegment, policy.GetHeldCells("R01"));
        Assert.True(policy.Revision > revisionBefore);
        Assert.Equal(firstSegment, policy.GetHeldCells("R01"));

        GridPosition[] copied = Assert.IsType<GridPosition[]>(
            policy.GetHeldCellsCopy("R01"));
        copied[0] = new GridPosition(99, 99);
        Assert.Equal(firstSegment, policy.GetHeldCells("R01"));

        ReservationResult blocked = policy.TryReserve(
            "R02",
            new[]
            {
                new GridPosition(5, 4),
                new GridPosition(5, 5),
                new GridPosition(5, 6),
            });

        Assert.False(blocked.IsGranted);
        Assert.Equal(ReservationOutcome.BlockedByOccupancy, blocked.Outcome);
        Assert.Equal("R01", blocked.BlockingRobotId);
        Assert.Equal(new GridPosition(5, 5), blocked.BlockingCell);
        Assert.Empty(policy.GetHeldCells("R02"));
        IReadOnlyDictionary<string, IReadOnlyList<string>> waitFor =
            policy.GetWaitForEdgesCopy();
        Assert.Equal(new[] { "R01" }, waitFor["R02"]);

        Assert.True(policy.Release("R01"));
        Assert.Empty(policy.GetHeldCells("R01"));
        Assert.Equal(0, policy.HoldingCount);
    }

    [Fact]
    public void IDeadlockVictimPolicy_ReturnsCandidateWithoutMutatingRequest()
    {
        IDeadlockVictimPolicy policy = new ConfiguredDeadlockVictimPolicy();
        var candidates = new[]
        {
            Candidate("R03", waitingSince: 50, remaining: 10),
            Candidate("R01", waitingSince: 10, remaining: 10),
            Candidate("R02", waitingSince: 30, remaining: 5),
        };
        RecoveryCandidate[] originalCandidates = candidates.ToArray();
        string[] cycle = { "R01", "R02", "R03" };
        string[] originalCycle = cycle.ToArray();
        var request = new DeadlockVictimSelectionRequest(
            candidates,
            DeadlockVictimRule.LongestWaiting,
            Random: null,
            Tick: 100,
            Cycle: cycle);

        RecoveryCandidate? first = policy.SelectVictim(request);
        RecoveryCandidate? second = policy.SelectVictim(request);

        Assert.Equal("R01", first?.RobotId);
        Assert.Equal(first, second);
        Assert.Equal(originalCandidates, candidates);
        Assert.Equal(originalCycle, cycle);
        Assert.Null(policy.SelectVictim(request with
        {
            Candidates = Array.Empty<RecoveryCandidate>(),
            Cycle = Array.Empty<string>(),
        }));
    }

    [Fact]
    public void GetWaitForEdgesCopy_PreservesAllBlockersDeterministically()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        ITrafficPolicy policy = new TrafficController(new IntersectionMap(map));
        Assert.True(policy.TryReserve(
            "R01",
            new[] { new GridPosition(5, 6) }).IsGranted);
        Assert.True(policy.TryReserve(
            "R02",
            new[] { new GridPosition(5, 4) }).IsGranted);

        ReservationResult blocked = policy.TryReserve(
            "R03",
            new[]
            {
                new GridPosition(5, 4),
                new GridPosition(5, 5),
                new GridPosition(5, 6),
            });

        Assert.Equal(ReservationOutcome.BlockedByOccupancy, blocked.Outcome);
        Assert.Equal("R02", blocked.BlockingRobotId);
        Assert.Equal(new GridPosition(5, 4), blocked.BlockingCell);
        IReadOnlyDictionary<string, IReadOnlyList<string>> first =
            policy.GetWaitForEdgesCopy();
        IReadOnlyDictionary<string, IReadOnlyList<string>> second =
            policy.GetWaitForEdgesCopy();
        Assert.Equal(new[] { "R01", "R02" }, first["R03"]);
        Assert.Equal(first["R03"], second["R03"]);
    }

    private static RecoveryCandidate Candidate(
        string id,
        long waitingSince,
        int remaining) =>
        new(
            id,
            waitingSince,
            remaining,
            SafeTarget: new GridPosition(0, 0),
            FirstStep: new GridPosition(0, 1),
            RequiresReplan: false);
}
