using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class SimulationRunControlTests
{
    [Fact]
    public void NewControl_IsStoppedAndDoesNotRequestSceneReset()
    {
        var control = new SimulationRunControl();

        Assert.Equal(SimulationRunState.Stopped, control.State);
        Assert.True(control.IsStopped);
        Assert.False(control.IsActive);
        Assert.False(control.CanAdvance);
        Assert.False(control.RequiresNewScene);
        Assert.Null(control.LastRejectionReason);
    }

    [Fact]
    public void ContinuousRun_PauseResume_CanAdvanceOnlyInRunning()
    {
        var control = new SimulationRunControl();

        Assert.True(control.TryStartNewRun());
        Assert.Equal(SimulationRunState.Running, control.State);
        Assert.True(control.CanAdvance);

        Assert.True(control.TryPause());
        Assert.Equal(SimulationRunState.Paused, control.State);
        Assert.False(control.CanAdvance);

        Assert.True(control.TryResume());
        Assert.Equal(SimulationRunState.Running, control.State);
        Assert.True(control.CanAdvance);
    }

    [Fact]
    public void Step_IsSingleRequestAndCompletesBackToPaused()
    {
        var control = CreatePaused();

        Assert.True(control.TryStep());
        Assert.Equal(SimulationRunState.Stepping, control.State);
        Assert.True(control.CanAdvance);
        Assert.False(control.TryStep());
        Assert.Contains("不能单步", control.LastRejectionReason);

        Assert.True(control.CompleteStep());
        Assert.Equal(SimulationRunState.Paused, control.State);
        Assert.False(control.CanAdvance);
        Assert.False(control.CompleteStep());
    }

    [Theory]
    [InlineData(SimulationRunState.Running)]
    [InlineData(SimulationRunState.Paused)]
    [InlineData(SimulationRunState.Stepping)]
    public void Stop_FromActiveBoundaryStates_EntersStoppingThenStopped(
        SimulationRunState source)
    {
        SimulationRunControl control = CreateInState(source);

        Assert.True(control.TryStop());
        Assert.Equal(SimulationRunState.Stopping, control.State);
        Assert.False(control.CanAdvance);
        Assert.True(control.IsStopping);
        Assert.False(control.TryStop());

        Assert.True(control.CompleteStop());
        Assert.Equal(SimulationRunState.Stopped, control.State);
        Assert.True(control.RequiresNewScene);
        Assert.False(control.TryStartNewRun());
    }

    [Fact]
    public void Fault_BlocksAdvanceAndOnlyManualResetExits()
    {
        var control = new SimulationRunControl();
        Assert.True(control.TryStartNewRun());

        Assert.True(control.TryFault("同格冲突"));
        Assert.Equal(SimulationRunState.Faulted, control.State);
        Assert.True(control.IsFaulted);
        Assert.False(control.CanAdvance);
        Assert.False(control.TryStartNewRun());
        Assert.False(control.TryResume());
        Assert.False(control.TryStep());
        Assert.False(control.TryStop());

        Assert.True(control.TryResetFromFault());
        Assert.Equal(SimulationRunState.Stopped, control.State);
        Assert.True(control.RequiresNewScene);
        Assert.False(control.TryStartNewRun());

        control.ResetForNewScene();
        Assert.True(control.TryStartNewRun());
    }

    [Fact]
    public void HostFailureWhileStopped_StillEntersFaulted()
    {
        var control = new SimulationRunControl();

        Assert.True(control.TryFault("后台线程异常"));
        Assert.Equal(SimulationRunState.Faulted, control.State);
        Assert.False(control.TryStartNewRun());
    }

    [Fact]
    public void LocalFailure_DoesNotEnterFaultedAutomatically()
    {
        var control = new SimulationRunControl();
        control.TryStartNewRun();

        // 局部机器人失败由 Fleet 的 DispatchState 表达；运行控制不提供“自动升级”入口调用。
        Assert.Equal(SimulationRunState.Running, control.State);
        Assert.False(control.IsFaulted);
    }

    [Fact]
    public void InvalidTransition_IsRejectedWithReadableReasonAndStateUnchanged()
    {
        var control = new SimulationRunControl();

        Assert.False(control.TryPause());
        Assert.Equal(SimulationRunState.Stopped, control.State);
        Assert.Contains("Stopped", control.LastRejectionReason);

        Assert.False(control.CompleteStep());
        Assert.Equal(SimulationRunState.Stopped, control.State);
        Assert.Contains("没有待完成", control.LastRejectionReason);
    }

    [Fact]
    public void ResetForNewScene_ClearsStopAndFaultRestartRequests()
    {
        var control = new SimulationRunControl();
        control.TryStartNewRun();
        control.TryStop();
        control.CompleteStop();

        control.ResetForNewScene();

        Assert.Equal(SimulationRunState.Stopped, control.State);
        Assert.False(control.RequiresNewScene);

        control.TryStartNewRun();
        control.TryFault("故障");
        control.TryResetFromFault();
        control.ResetForNewScene();
        Assert.False(control.RequiresNewScene);
    }

    [Fact]
    public void SuccessfulTransitions_AreJournaledWithFaultReason()
    {
        var control = new SimulationRunControl();

        Assert.True(control.TryStartNewRun());
        Assert.True(control.TryPause());
        Assert.True(control.TryResume());
        Assert.True(control.TryFault("同格冲突"));
        Assert.True(control.TryResetFromFault());

        IReadOnlyList<SimulationRunTransition> events = control.GetTransitions();
        Assert.Equal(5, events.Count);
        Assert.Equal(Enumerable.Range(1, 5).Select(value => (long)value),
            events.Select(value => value.Sequence));
        Assert.Equal(
            new[]
            {
                SimulationRunState.Stopped,
                SimulationRunState.Running,
                SimulationRunState.Paused,
                SimulationRunState.Running,
                SimulationRunState.Faulted,
            },
            events.Select(value => value.From));
        Assert.Equal(SimulationRunState.Faulted, events[3].To);
        Assert.Equal("同格冲突", events[3].Reason);
        Assert.Equal(SimulationRunState.Stopped, events[4].To);
    }

    [Fact]
    public void RejectedTransition_DoesNotAppendJournalEvent()
    {
        var control = new SimulationRunControl();
        Assert.True(control.TryStartNewRun());
        int count = control.GetTransitions().Count;

        Assert.False(control.TryResume());

        Assert.Equal(count, control.GetTransitions().Count);
    }

    [Fact]
    public void TransitionJournal_IsBounded()
    {
        var control = new SimulationRunControl();
        for (int i = 0; i < SimulationRunControl.TransitionCapacity + 20; i++)
        {
            Assert.True(control.TryStartNewRun());
            Assert.True(control.TryFault($"故障 {i}"));
            Assert.True(control.TryResetFromFault());
            control.ResetForNewScene();
        }

        IReadOnlyList<SimulationRunTransition> events = control.GetTransitions();
        Assert.Equal(SimulationRunControl.TransitionCapacity, events.Count);
        Assert.True(events[^1].Sequence > SimulationRunControl.TransitionCapacity);
    }

    private static SimulationRunControl CreatePaused()
    {
        var control = new SimulationRunControl();
        control.TryStartNewRun();
        control.TryPause();
        return control;
    }

    private static SimulationRunControl CreateInState(SimulationRunState state)
    {
        var control = new SimulationRunControl();
        control.TryStartNewRun();

        switch (state)
        {
            case SimulationRunState.Running:
                break;
            case SimulationRunState.Paused:
                control.TryPause();
                break;
            case SimulationRunState.Stepping:
                control.TryPause();
                control.TryStep();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "测试未定义该来源状态。");
        }

        return control;
    }
}
