using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Tests;

/// <summary>
/// 任务状态机测试。重点覆盖「不允许的迁移」与「终态绝对稳定」，
/// 这两类错误会让产能虚高而在界面上看不出来。
/// </summary>
public class TaskStateMachineTests
{
    private static SortingTask CreateTask(double created = 0.0) =>
        new("T1", "P1", "D1", created);

    [Fact]
    public void NewTask_StartsInCreatedState()
    {
        SortingTask task = CreateTask();

        Assert.Equal(TaskState.Created, task.State);
        Assert.Null(task.AssignedRobotId);
        Assert.False(task.IsTerminal);
    }

    [Fact]
    public void HappyPath_TransitionsInOrder()
    {
        SortingTask task = CreateTask();

        Assert.True(TaskStateMachine.TryTransition(task, TaskState.Assigned, 1.0).Accepted);
        Assert.True(TaskStateMachine.TryTransition(task, TaskState.ToPickup, 2.0).Accepted);
        Assert.True(TaskStateMachine.TryTransition(task, TaskState.Picking, 3.0).Accepted);
        Assert.True(TaskStateMachine.TryTransition(task, TaskState.ToDrop, 4.0).Accepted);
        Assert.True(TaskStateMachine.TryTransition(task, TaskState.Dropping, 5.0).Accepted);
        Assert.True(TaskStateMachine.TryTransition(task, TaskState.Completed, 6.0).Accepted);

        Assert.Equal(TaskState.Completed, task.State);
        Assert.True(task.IsTerminal);
        Assert.Equal(6.0, task.FinishedSeconds);
        Assert.Equal(6.0, task.CycleSeconds);
    }

    [Fact]
    public void Assigned_SetsStartedSeconds()
    {
        SortingTask task = CreateTask(created: 10.0);

        TaskStateMachine.TryTransition(task, TaskState.Assigned, 15.0);

        Assert.Equal(15.0, task.StartedSeconds);
    }

    [Fact]
    public void TerminalState_RejectsAnyFurtherTransition()
    {
        // 这是产能重复计数的根源：Completed 一旦被改回 Dropping，
        // 下一次 Dropping→Completed 就会被再计一次。
        SortingTask task = CreateTask();
        TaskStateMachine.TryTransition(task, TaskState.Assigned, 1.0);
        TaskStateMachine.TryTransition(task, TaskState.ToPickup, 2.0);
        TaskStateMachine.TryTransition(task, TaskState.Picking, 3.0);
        TaskStateMachine.TryTransition(task, TaskState.ToDrop, 4.0);
        TaskStateMachine.TryTransition(task, TaskState.Dropping, 5.0);
        TaskStateMachine.TryTransition(task, TaskState.Completed, 6.0);

        foreach (TaskState target in Enum.GetValues<TaskState>())
        {
            Assert.False(TaskStateMachine.TryTransition(task, target, 99.0).Accepted);
        }

        Assert.Equal(TaskState.Completed, task.State);
        Assert.Equal(6.0, task.FinishedSeconds);
    }

    [Theory]
    [InlineData(TaskState.Created, TaskState.ToPickup)]
    [InlineData(TaskState.Created, TaskState.Completed)]
    [InlineData(TaskState.Assigned, TaskState.Picking)]
    [InlineData(TaskState.ToPickup, TaskState.ToDrop)]
    [InlineData(TaskState.Picking, TaskState.Completed)]
    [InlineData(TaskState.ToDrop, TaskState.Completed)]
    [InlineData(TaskState.Dropping, TaskState.ToPickup)]
    [InlineData(TaskState.AwaitingReassignment, TaskState.Picking)]
    public void SkippingStates_IsRejected(TaskState from, TaskState to)
    {
        Assert.False(TaskStateMachine.IsAllowed(from, to));
    }

    [Fact]
    public void Failed_IsAllowedFromEveryNonTerminalState()
    {
        // 失败必须能从任意非终态进入：卡住的任务不能永远挂着。
        foreach (TaskState from in new[]
                 {
                     TaskState.Created, TaskState.Assigned, TaskState.ToPickup,
                     TaskState.Picking, TaskState.ToDrop, TaskState.Dropping,
                     TaskState.Returning, TaskState.AwaitingReassignment,
                 })
        {
            Assert.True(TaskStateMachine.IsAllowed(from, TaskState.Failed), $"{from} → Failed 应当允许。");
        }
    }

    [Fact]
    public void Reassignment_RequiresExplicitToPickupAndAssignedEdges()
    {
        Assert.True(TaskStateMachine.IsAllowed(
            TaskState.ToPickup,
            TaskState.AwaitingReassignment));
        Assert.True(TaskStateMachine.IsAllowed(
            TaskState.AwaitingReassignment,
            TaskState.Assigned));
    }

    [Fact]
    public void TryBeginDwell_SetsRemainingFromStation()
    {
        SortingTask task = CreateTask();
        TaskStateMachine.TryTransition(task, TaskState.Assigned, 1.0);
        TaskStateMachine.TryTransition(task, TaskState.ToPickup, 2.0);

        Station pickup = Station.Create("P1", StationKind.Pickup, new GridPosition(1, 1), 2.5);
        TaskTransition transition = TaskStateMachine.TryBeginDwell(task, pickup, 3.0);

        Assert.True(transition.Accepted);
        Assert.Equal(TaskState.Picking, task.State);
        Assert.Equal(2.5, task.RemainingDwellSeconds);
    }

    [Fact]
    public void TryBeginDwell_RejectsWrongStationKindForState()
    {
        SortingTask task = CreateTask();
        TaskStateMachine.TryTransition(task, TaskState.Assigned, 1.0);
        TaskStateMachine.TryTransition(task, TaskState.ToPickup, 2.0);

        // 到了上货格却拿卸货站点来开停留，属于调用方用错，必须拒绝。
        Station drop = Station.Create("D1", StationKind.Drop, new GridPosition(2, 2));
        Assert.False(TaskStateMachine.TryBeginDwell(task, drop, 3.0).Accepted);
        Assert.Equal(TaskState.ToPickup, task.State);
    }

    [Fact]
    public void AdvanceDwell_CountsDownAndSignalsCompletion()
    {
        SortingTask task = CreateTask();
        TaskStateMachine.TryTransition(task, TaskState.Assigned, 1.0);
        TaskStateMachine.TryTransition(task, TaskState.ToPickup, 2.0);

        Station pickup = Station.Create("P1", StationKind.Pickup, new GridPosition(1, 1), 2.0);
        TaskStateMachine.TryBeginDwell(task, pickup, 3.0);

        // 2 秒停留，按 0.05s 步长推进。
        Assert.False(TaskStateMachine.AdvanceDwell(task, 1.0));
        Assert.Equal(1.0, task.RemainingDwellSeconds, precision: 9);

        Assert.False(TaskStateMachine.AdvanceDwell(task, 0.9));
        Assert.True(TaskStateMachine.AdvanceDwell(task, 0.2), "累计超过 2 秒后应报告停留结束。");
        Assert.Equal(0.0, task.RemainingDwellSeconds, precision: 9);
    }

    [Fact]
    public void AdvanceDwell_DoesNothingOutsideDwellStates()
    {
        SortingTask task = CreateTask();

        Assert.False(TaskStateMachine.AdvanceDwell(task, 1.0));
        Assert.Equal(0.0, task.RemainingDwellSeconds);
    }

    [Fact]
    public void AdvanceDwell_RejectsNegativeDelta()
    {
        SortingTask task = CreateTask();

        Assert.Throws<ArgumentOutOfRangeException>(() => TaskStateMachine.AdvanceDwell(task, -0.1));
    }
}

public class TaskEventTraceTests
{
    [Fact]
    public void Trace_IsBoundedAndKeepsMonotonicSequences()
    {
        var trace = new TaskEventTrace(capacity: 3);
        var task = new SortingTask("T1", "P1", "D1", 0.0);

        trace.RecordCreated(task, tickCount: 0, nowSeconds: 0.0);
        for (int i = 1; i <= 4; i++)
        {
            trace.RecordTransition(
                task,
                TaskState.Created,
                TaskState.Created,
                tickCount: i,
                nowSeconds: i * 0.05);
        }

        IReadOnlyList<TaskEvent> events = trace.Snapshot();
        Assert.Equal(3, events.Count);
        Assert.Equal(new long[] { 3, 4, 5 }, events.Select(item => item.Sequence));
        Assert.Equal(2, events[0].TickCount);
        Assert.Equal(4, events[^1].TickCount);
    }
}

/// <summary>
/// 产能统计测试。核心是「同一任务只计一次」。
/// </summary>
public class ThroughputMetricsTests
{
    private static SortingTask CompletedTask(string id, double created, double finished)
    {
        // 通过状态机走完正常流程，而不是直接写 State：
        // 后者需要 internal 访问，且会绕过「终态才计产能」这一前提。
        var task = new SortingTask(id, "P1", "D1", created);
        TaskStateMachine.TryTransition(task, TaskState.Assigned, created);
        TaskStateMachine.TryTransition(task, TaskState.ToPickup, created);
        TaskStateMachine.TryTransition(task, TaskState.Picking, created);
        TaskStateMachine.TryTransition(task, TaskState.ToDrop, created);
        TaskStateMachine.TryTransition(task, TaskState.Dropping, created);
        TaskStateMachine.TryTransition(task, TaskState.Completed, finished);
        return task;
    }

    [Fact]
    public void RecordCompleted_CountsOnce()
    {
        var metrics = new ThroughputMetrics();
        SortingTask task = CompletedTask("T1", 0.0, 10.0);

        Assert.True(metrics.RecordCompleted(task));
        Assert.Equal(1, metrics.CompletedTasks);
    }

    [Fact]
    public void RecordCompleted_RepeatedCallDoesNotDoubleCount()
    {
        // 这是最容易被忽略、也最危险的一类错误：
        // 完成数虚高会让吞吐量虚高，而界面上完全看不出来。
        var metrics = new ThroughputMetrics();
        SortingTask task = CompletedTask("T1", 0.0, 10.0);

        Assert.True(metrics.RecordCompleted(task));
        Assert.False(metrics.RecordCompleted(task));
        Assert.False(metrics.RecordCompleted(task));

        Assert.Equal(1, metrics.CompletedTasks);
    }

    [Fact]
    public void DifferentTasks_CountSeparately()
    {
        var metrics = new ThroughputMetrics();

        metrics.RecordCompleted(CompletedTask("T1", 0.0, 5.0));
        metrics.RecordCompleted(CompletedTask("T2", 0.0, 7.0));

        Assert.Equal(2, metrics.CompletedTasks);
    }

    [Fact]
    public void TaskCountedAsCompleted_CannotAlsoCountAsFailed()
    {
        // 一个任务只能进一种终态，统计口径也必须互斥。
        var metrics = new ThroughputMetrics();
        SortingTask task = CompletedTask("T1", 0.0, 10.0);

        metrics.RecordCompleted(task);

        Assert.False(metrics.RecordFailed(task));
        Assert.Equal(0, metrics.FailedTasks);
    }

    [Fact]
    public void Throughput_IsCompletedPerSimulatedMinute()
    {
        var metrics = new ThroughputMetrics();
        metrics.RecordCompleted(CompletedTask("T1", 0.0, 10.0));
        metrics.RecordCompleted(CompletedTask("T2", 0.0, 20.0));

        // 2 个任务 / 2 分钟 = 1 个/分钟
        ThroughputSnapshot snapshot = metrics.GetSnapshot(simulatedSeconds: 120.0);

        Assert.Equal(1.0, snapshot.ThroughputPerMinute, precision: 9);
    }

    [Fact]
    public void Throughput_ZeroDuration_IsZeroNotInfinity()
    {
        var metrics = new ThroughputMetrics();
        metrics.RecordCompleted(CompletedTask("T1", 0.0, 10.0));

        ThroughputSnapshot snapshot = metrics.GetSnapshot(simulatedSeconds: 0.0);

        Assert.Equal(0.0, snapshot.ThroughputPerMinute);
    }

    [Fact]
    public void AverageCycle_AveragesCompletedTasks()
    {
        var metrics = new ThroughputMetrics();
        metrics.RecordCompleted(CompletedTask("T1", 0.0, 10.0));
        metrics.RecordCompleted(CompletedTask("T2", 0.0, 20.0));

        ThroughputSnapshot snapshot = metrics.GetSnapshot(60.0);

        Assert.Equal(15.0, snapshot.AverageCycleSeconds!.Value, precision: 9);
    }

    [Fact]
    public void AverageCycle_NullWhenNothingCompleted()
    {
        var metrics = new ThroughputMetrics();

        Assert.Null(metrics.GetSnapshot(60.0).AverageCycleSeconds);
    }

    [Fact]
    public void GetSnapshot_RejectsNegativeDuration()
    {
        var metrics = new ThroughputMetrics();

        Assert.Throws<ArgumentOutOfRangeException>(() => metrics.GetSnapshot(-1.0));
    }

    [Fact]
    public void Reset_ClearsEverything()
    {
        var metrics = new ThroughputMetrics();
        metrics.RecordCompleted(CompletedTask("T1", 0.0, 10.0));

        metrics.Reset();

        Assert.Equal(0, metrics.CompletedTasks);
        Assert.Null(metrics.GetSnapshot(60.0).AverageCycleSeconds);

        // 重置后同一任务可以重新计数，用于「换场地重跑」场景。
        Assert.True(metrics.RecordCompleted(CompletedTask("T1", 0.0, 10.0)));
    }
}
