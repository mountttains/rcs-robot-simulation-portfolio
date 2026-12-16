using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class ControlledBottleneckAppointmentTableTests
{
    private static readonly BottleneckAppointmentOptions Options =
        new(
            SlotTicks: 10,
            SlotsPerDirectionTurn: 2,
            MaxPendingPerDirection: 8,
            MissCooldownTicks: 5);

    [Fact]
    public void Request_AssignsCoarseSlotsAndBoundedDirectionBatches()
    {
        var table = new ControlledBottleneckAppointmentTable(Options);

        BottleneckAppointmentSlot forward1 = AssertSlot(
            table.Request(
                "F1",
                BottleneckAppointmentDirection.Forward,
                tick: 3));
        BottleneckAppointmentSlot forward2 = AssertSlot(
            table.Request(
                "F2",
                BottleneckAppointmentDirection.Forward,
                tick: 3));
        BottleneckAppointmentSlot reverse = AssertSlot(
            table.Request(
                "R1",
                BottleneckAppointmentDirection.Reverse,
                tick: 3));

        Assert.Equal(10, forward1.StartTick);
        Assert.Equal(20, forward2.StartTick);
        Assert.Equal(30, reverse.StartTick);
        Assert.Equal(40, reverse.EndTick);
        Assert.Equal(1, table.DirectionSwitchCount);
        Assert.Equal(27, table.MaxWaitTicksObserved);
    }

    [Fact]
    public void SingleDirection_ContinuesAcrossTurnBoundaryWithoutSwitch()
    {
        var table = new ControlledBottleneckAppointmentTable(Options);

        BottleneckAppointmentSlot first = AssertSlot(
            table.Request(
                "F1",
                BottleneckAppointmentDirection.Forward,
                tick: 0));
        BottleneckAppointmentSlot second = AssertSlot(
            table.Request(
                "F2",
                BottleneckAppointmentDirection.Forward,
                tick: 0));
        BottleneckAppointmentSlot third = AssertSlot(
            table.Request(
                "F3",
                BottleneckAppointmentDirection.Forward,
                tick: 0));

        Assert.Equal(0, first.StartTick);
        Assert.Equal(10, second.StartTick);
        Assert.Equal(20, third.StartTick);
        Assert.Equal(0, table.DirectionSwitchCount);
    }

    [Fact]
    public void OppositeDirection_WaitsForOldestReadyRequestWhenTurnIsFree()
    {
        var table = new ControlledBottleneckAppointmentTable(Options);
        AssertSlot(
            table.Request(
                "F1",
                BottleneckAppointmentDirection.Forward,
                tick: 0));
        BottleneckAppointmentSlot reverse = AssertSlot(
            table.Request(
                "R1",
                BottleneckAppointmentDirection.Reverse,
                tick: 1));
        BottleneckAppointmentSlot forward = AssertSlot(
            table.Request(
                "F2",
                BottleneckAppointmentDirection.Forward,
                tick: 2));

        Assert.Equal(10, reverse.StartTick);
        Assert.Equal(20, forward.StartTick);
        Assert.Equal(2, table.DirectionSwitchCount);
    }

    [Fact]
    public void EntryTicket_IsEarlyAllowedOnceAndRequiresExplicitCompletion()
    {
        var table = new ControlledBottleneckAppointmentTable(Options);
        BottleneckAppointmentSlot slot = AssertSlot(
            table.Request(
                "F1",
                BottleneckAppointmentDirection.Forward,
                tick: 3));

        BottleneckAppointmentResult early =
            table.TryEnter("F1", tick: 9);
        BottleneckAppointmentResult permitted =
            table.TryEnter("F1", tick: 10);
        BottleneckAppointmentResult repeated =
            table.TryEnter("F1", tick: 11);
        bool completed = table.CompleteEntry(
            "F1",
            tick: 20);

        Assert.Equal(
            BottleneckAppointmentStatus.Early,
            early.Status);
        Assert.Equal(
            BottleneckAppointmentStatus.Permitted,
            permitted.Status);
        Assert.Equal(slot, permitted.Slot);
        Assert.Equal(
            BottleneckAppointmentStatus.AlreadyConsumed,
            repeated.Status);
        Assert.True(completed);
        Assert.Equal(1, table.PermittedCount);
        Assert.Equal(0, table.PendingCount);
        Assert.Equal(0, table.ScheduledCount);
    }

    [Fact]
    public void MissedSlot_ExpiresCoolsDownAndIsRescheduled()
    {
        var table = new ControlledBottleneckAppointmentTable(Options);
        AssertSlot(
            table.Request(
                "F1",
                BottleneckAppointmentDirection.Forward,
                tick: 0));

        BottleneckAppointmentResult expired =
            table.TryEnter("F1", tick: 10);
        BottleneckAppointmentResult cooling =
            table.Request(
                "F1",
                BottleneckAppointmentDirection.Forward,
                tick: 11);
        BottleneckAppointmentSlot rebooked = AssertSlot(
            table.Request(
                "F1",
                BottleneckAppointmentDirection.Forward,
                tick: 15));

        Assert.Equal(
            BottleneckAppointmentStatus.Expired,
            expired.Status);
        Assert.Equal(
            BottleneckAppointmentStatus.Cooldown,
            cooling.Status);
        Assert.Equal(20, rebooked.StartTick);
        Assert.Equal(1, table.ExpiredCount);
        Assert.Equal(0, table.PermittedCount);
    }

    private static BottleneckAppointmentSlot AssertSlot(
        BottleneckAppointmentResult result)
    {
        Assert.Equal(
            BottleneckAppointmentStatus.Scheduled,
            result.Status);
        return Assert.IsType<BottleneckAppointmentSlot>(
            result.Slot);
    }
}
