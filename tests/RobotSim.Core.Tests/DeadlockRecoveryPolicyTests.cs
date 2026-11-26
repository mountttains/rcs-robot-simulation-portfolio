using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 死锁受害者选择策略测试。
/// </summary>
/// <remarks>
/// 策略是纯函数，脱离仿真就能验证「选谁」与「是否可复现」，
/// 这比在整条调度链里间接观察更直接，也让反向实验有独立判据。
/// </remarks>
public class DeadlockRecoveryPolicyTests
{
    private static RecoveryCandidate Candidate(string id, long waitingSince, int remaining) =>
        new(id, waitingSince, remaining, new GridPosition(0, 0), new GridPosition(0, 1), RequiresReplan: false);

    [Fact]
    public void LongestWaiting_PicksOldestWaiter()
    {
        var candidates = new[]
        {
            Candidate("R03", waitingSince: 50, remaining: 10),
            Candidate("R01", waitingSince: 10, remaining: 10),
            Candidate("R02", waitingSince: 30, remaining: 10),
        };

        RecoveryCandidate? victim = DeadlockRecoveryPolicy.SelectVictim(
            candidates,
            DeadlockVictimRule.LongestWaiting);

        Assert.NotNull(victim);
        Assert.Equal("R01", victim!.Value.RobotId);
    }

    [Fact]
    public void LongestWaiting_TieBreaksByShortestRemainingPath()
    {
        var candidates = new[]
        {
            Candidate("R01", waitingSince: 10, remaining: 20),
            Candidate("R02", waitingSince: 10, remaining: 5),
        };

        RecoveryCandidate? victim = DeadlockRecoveryPolicy.SelectVictim(
            candidates,
            DeadlockVictimRule.LongestWaiting);

        Assert.Equal("R02", victim!.Value.RobotId);
    }

    [Fact]
    public void LongestWaiting_AllTies_PicksLowestIdDeterministically()
    {
        var candidates = new[]
        {
            Candidate("R09", waitingSince: 10, remaining: 5),
            Candidate("R02", waitingSince: 10, remaining: 5),
            Candidate("R05", waitingSince: 10, remaining: 5),
        };

        RecoveryCandidate? victim = DeadlockRecoveryPolicy.SelectVictim(
            candidates,
            DeadlockVictimRule.LongestWaiting);

        Assert.Equal("R02", victim!.Value.RobotId);
    }

    [Fact]
    public void ShortestRemaining_PicksRobotWithLeastPathLeft()
    {
        var candidates = new[]
        {
            Candidate("R01", waitingSince: 10, remaining: 30),
            Candidate("R02", waitingSince: 99, remaining: 3),
        };

        RecoveryCandidate? victim = DeadlockRecoveryPolicy.SelectVictim(
            candidates,
            DeadlockVictimRule.ShortestRemaining);

        Assert.Equal("R02", victim!.Value.RobotId);
    }

    [Fact]
    public void EmptyCandidates_ReturnsNull()
    {
        Assert.Null(DeadlockRecoveryPolicy.SelectVictim(
            Array.Empty<RecoveryCandidate>(),
            DeadlockVictimRule.LongestWaiting));
    }

    [Fact]
    public void RandomRule_WithoutRandomSource_FallsBackToDeterministicPick()
    {
        // 反向实验的护栏：没有随机源时绝不引入不可复现行为。
        var candidates = new[]
        {
            Candidate("R07", waitingSince: 10, remaining: 5),
            Candidate("R03", waitingSince: 10, remaining: 5),
        };

        RecoveryCandidate? first = DeadlockRecoveryPolicy.SelectVictim(
            candidates,
            DeadlockVictimRule.Random,
            random: null);

        RecoveryCandidate? second = DeadlockRecoveryPolicy.SelectVictim(
            candidates,
            DeadlockVictimRule.Random,
            random: null);

        Assert.Equal("R03", first!.Value.RobotId);
        Assert.Equal(first.Value.RobotId, second!.Value.RobotId);
    }

    [Fact]
    public void RandomRule_SameSeed_SameSequence()
    {
        var candidates = new[]
        {
            Candidate("R01", waitingSince: 10, remaining: 5),
            Candidate("R02", waitingSince: 11, remaining: 5),
            Candidate("R03", waitingSince: 12, remaining: 5),
            Candidate("R04", waitingSince: 13, remaining: 5),
        };

        string[] first = DrawSequence(candidates, seed: 424242, draws: 20);
        string[] second = DrawSequence(candidates, seed: 424242, draws: 20);

        Assert.Equal(first, second);
    }

    [Fact]
    public void RandomRule_DifferentSeeds_ProduceDifferentSequences()
    {
        // 证明随机源真的参与选择——否则「同种子一致」只是因为根本没随机。
        var candidates = new[]
        {
            Candidate("R01", waitingSince: 10, remaining: 5),
            Candidate("R02", waitingSince: 11, remaining: 5),
            Candidate("R03", waitingSince: 12, remaining: 5),
            Candidate("R04", waitingSince: 13, remaining: 5),
        };

        string[] first = DrawSequence(candidates, seed: 1, draws: 40);
        string[] second = DrawSequence(candidates, seed: 999_983, draws: 40);

        Assert.NotEqual(first, second);
    }

    private static string[] DrawSequence(
        IReadOnlyList<RecoveryCandidate> candidates,
        int seed,
        int draws)
    {
        var random = new Random(seed);
        var picked = new string[draws];

        for (int i = 0; i < draws; i++)
        {
            picked[i] = DeadlockRecoveryPolicy
                .SelectVictim(candidates, DeadlockVictimRule.Random, random)!
                .Value
                .RobotId;
        }

        return picked;
    }
}
