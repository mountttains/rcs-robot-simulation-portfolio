using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 连续机器人测试：位姿积分、单槽覆盖、两类指令与零值停止。
/// </summary>
public class AgvRobotTests
{
    private const double Delta = 0.05;

    private static AgvRobot CreateRobot(
        double maxSpeed = 1.5,
        double acceleration = 2.0,
        double angularSpeed = 90.0,
        double headingRadians = 0.0) =>
        new("R01", new Pose2D(0.0, 0.0, headingRadians), maxSpeed, acceleration, angularSpeed);

    private static void RunUntilIdle(AgvRobot robot, int maxSteps = 100_000)
    {
        for (int i = 0; i < maxSteps && !robot.IsIdle; i++)
        {
            robot.Advance(Delta);
        }
    }

    [Fact]
    public void Move_AdvancesAlongHeading()
    {
        var robot = CreateRobot(headingRadians: 0.0);
        robot.PutCommand(new RobotCommand.Move(2.0));

        RunUntilIdle(robot);

        // θ=0 是 +X 方向，位移应全部落在 X 上。
        Assert.Equal(2.0, robot.Pose.XMeters, precision: 6);
        Assert.Equal(0.0, robot.Pose.YMeters, precision: 9);
    }

    [Fact]
    public void Move_NegativeDistance_IsRejected()
    {
        // 本阶段机器人物理上不支持倒车：负距在指令构造处就被拒绝，
        // 而不是让各条通道自己判断。要回到身后的格必须先原地掉头。
        Assert.Throws<ArgumentOutOfRangeException>(() => new RobotCommand.Move(-1.0));

        // 零距合法：它是停止命令，不是无意义的负长度。
        var zero = new RobotCommand.Move(0.0);
        Assert.Equal(0.0, zero.DistanceMeters);
        Assert.False(zero.IsReverse);
    }

    [Fact]
    public void Move_NonFiniteDistance_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RobotCommand.Move(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RobotCommand.Move(double.PositiveInfinity));
    }

    /// <summary>
    /// 退让只能靠「掉头后前进」回到身后的格，不能靠倒车。
    /// </summary>
    /// <remarks>
    /// **这个测试守住的是物理约束的落地位置**。倒车一旦在指令层可用，
    /// 任何通道（键盘、直连、死锁退让）都可能悄悄用上它，
    /// 而「退一格再进一格」这种循环在界面上就是无意义的前后抖动。
    /// 把约束放在 <see cref="RobotCommand.Move"/> 的构造处，
    /// 才能保证「没有倒退的可能性」是可证明的，而不是靠每个调用方自觉。
    /// </remarks>
    [Fact]
    public void Retreat_CannotMoveBackward_OnlyTurnsThenAdvances()
    {
        var robot = CreateRobot(headingRadians: 0.0);
        double startX = robot.Pose.XMeters;

        // 要把车往 −X 方向送，唯一合法的手段是先掉头。
        Assert.Throws<ArgumentOutOfRangeException>(() => robot.PutCommand(new RobotCommand.Move(-1.0)));

        // 被拒绝后位姿不得改变：抛异常的指令不能留下半个位移。
        Assert.Equal(startX, robot.Pose.XMeters, precision: 12);
        Assert.True(robot.IsIdle);

        robot.PutCommand(new RobotCommand.Turn(180.0));
        RunUntilIdle(robot);

        // 掉头后前进：位移方向与原来的车头相反，但车头确实已经转向了。
        robot.PutCommand(new RobotCommand.Move(1.0));
        RunUntilIdle(robot);

        Assert.Equal(startX - 1.0, robot.Pose.XMeters, precision: 6);
        Assert.Equal(Math.PI, Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians) * Math.PI / 180.0, precision: 6);
    }

    [Fact]
    public void Move_DisplacementComesFromSpeedIntegration()
    {
        // 「禁止瞬移」在机器人层的体现：任何一帧的位移都不超过 v_max·Δt。
        var robot = CreateRobot(maxSpeed: 1.5, acceleration: 10.0);
        robot.PutCommand(new RobotCommand.Move(10.0));

        Pose2D previous = robot.Pose;
        for (int i = 0; i < 2000 && !robot.IsIdle; i++)
        {
            robot.Advance(Delta);
            double step = previous.DistanceTo(robot.Pose);

            Assert.True(
                step <= 1.5 * Delta + 1e-6,
                $"第 {i} 帧位移 {step:0.######} 超过上限 {1.5 * Delta:0.######}。");

            previous = robot.Pose;
        }
    }

    [Fact]
    public void Move_StopsWithZeroSpeedAtEnd()
    {
        var robot = CreateRobot();
        robot.PutCommand(new RobotCommand.Move(1.0));

        RunUntilIdle(robot);

        Assert.Equal(0.0, robot.SpeedMps, precision: 9);
        Assert.Equal(ActiveMotion.None, robot.ActiveMotion);
    }

    [Fact]
    public void Move_SpeedRampsUpNotInstant()
    {
        // 真机起步有加速过程。起步第一帧速度应远小于上限。
        var robot = CreateRobot(maxSpeed: 1.5, acceleration: 2.0);
        robot.PutCommand(new RobotCommand.Move(5.0));

        robot.Advance(Delta);

        Assert.True(robot.SpeedMps > 0.0, "起步帧速度应大于 0。");
        Assert.True(robot.SpeedMps < 0.2, $"起步帧速度 {robot.SpeedMps:0.###} 过大，不像有加速过程。");
    }

    [Fact]
    public void Turn_RotatesByGivenDegrees()
    {
        var robot = CreateRobot(headingRadians: 0.0);
        robot.PutCommand(new RobotCommand.Turn(90.0));

        RunUntilIdle(robot);

        Assert.Equal(Math.PI / 2.0, robot.Pose.ThetaRadians, precision: 9);
    }

    [Fact]
    public void Turn_NegativeDegrees_RotatesCounterClockwise()
    {
        var robot = CreateRobot(headingRadians: 0.0);
        robot.PutCommand(new RobotCommand.Turn(-90.0));

        RunUntilIdle(robot);

        // −90° 归一化后是 270°。
        Assert.Equal(3.0 * Math.PI / 2.0, robot.Pose.ThetaRadians, precision: 9);
    }

    [Fact]
    public void Turn_SnapsToExactTargetWithoutResidue()
    {
        // 多次转向后不应累积误差。
        var robot = CreateRobot();

        for (int i = 0; i < 40; i++)
        {
            robot.PutCommand(new RobotCommand.Turn(90.0));
            RunUntilIdle(robot);
        }

        // 40 次 × 90° = 10 整圈，应回到 0。
        Assert.Equal(0.0, robot.Pose.ThetaRadians, precision: 9);
    }

    [Fact]
    public void PutCommand_OverwritesCommandNotYetStarted()
    {
        // 核心语义：不排队。两条指令先后入槽，第二条直接顶掉第一条。
        // 这个场景正是「上层一口气想下发整条路径」时会发生的事——
        // 真机只会执行最后一条，于是回环路径变成「只走最后一格」。
        var robot = CreateRobot();
        robot.PutCommand(new RobotCommand.Move(10.0));
        robot.PutCommand(new RobotCommand.Move(1.0));

        Assert.Equal(1, robot.OverwrittenCommandCount);

        RunUntilIdle(robot);
        Assert.Equal(1.0, robot.Pose.XMeters, precision: 6);
    }

    [Fact]
    public void PutCommand_DuringExecution_OverwritesActiveMotion()
    {
        // 执行中被覆盖：旧指令的剩余位移必须被丢弃，不能「先走完旧的再做新的」。
        var robot = CreateRobot();
        robot.PutCommand(new RobotCommand.Move(10.0));
        robot.Advance(Delta);

        // 这一帧已把指令从槽里取走，所以覆盖计数不会增加——那是槽的真实语义。
        robot.PutCommand(new RobotCommand.Move(1.0));

        Assert.True(robot.HasPendingCommand, "新指令应已入槽。");
    }

    [Fact]
    public void PutCommand_OverwriteDiscardsRemainingDistance()
    {
        var robot = CreateRobot();
        robot.PutCommand(new RobotCommand.Move(10.0));
        for (int i = 0; i < 20; i++)
        {
            robot.Advance(Delta);
        }

        double movedBeforeOverwrite = robot.Pose.XMeters;
        robot.PutCommand(new RobotCommand.Move(1.0));
        RunUntilIdle(robot);

        double totalMoved = robot.Pose.XMeters;

        // 只多走了 1 m 左右，而不是把原来的 10 m 走完。
        Assert.True(
            totalMoved - movedBeforeOverwrite < 1.5,
            $"覆盖后多走了 {totalMoved - movedBeforeOverwrite:0.###} m，说明旧指令仍在执行。");
    }

    [Fact]
    public void PutCommand_DuringTurn_OverwritesTurn()
    {
        var robot = CreateRobot();
        robot.PutCommand(new RobotCommand.Turn(180.0));
        robot.PutCommand(new RobotCommand.Move(1.0));

        Assert.Equal(1, robot.OverwrittenCommandCount);

        RunUntilIdle(robot);

        // 转向被覆盖，不应转到 180°；且应完成那 1 m 的位移。
        Assert.True(
            Math.Abs(robot.Pose.ThetaRadians - Math.PI) > 0.1,
            "转向应被覆盖，不应到达 180°。");
        Assert.Equal(1.0, robot.Pose.XMeters, precision: 6);
    }

    [Fact]
    public void Move_ZeroWhileMoving_DeceleratesInsteadOfHardStop()
    {
        var robot = CreateRobot(maxSpeed: 1.5, acceleration: 2.0);
        robot.PutCommand(new RobotCommand.Move(10.0));
        for (int i = 0; i < 20; i++)
        {
            robot.Advance(Delta);
        }

        double speedBeforeStop = robot.SpeedMps;
        Pose2D beforeStop = robot.Pose;
        robot.PutCommand(new RobotCommand.Move(0.0));

        Assert.True(speedBeforeStop > 0.5);
        Assert.Equal(speedBeforeStop, robot.SpeedMps, precision: 12);
        Assert.Equal(ActiveMotion.Moving, robot.ActiveMotion);

        RunUntilIdle(robot);

        Assert.True(robot.Pose.XMeters > beforeStop.XMeters);
        Assert.Equal(0.0, robot.SpeedMps, precision: 9);
    }

    [Fact]
    public void Turn_ZeroWhileTurning_StopsAtCurrentAngle()
    {
        var robot = CreateRobot(headingRadians: 0.0, angularSpeed: 90.0);
        robot.PutCommand(new RobotCommand.Turn(180.0));
        for (int i = 0; i < 5; i++)
        {
            robot.Advance(Delta);
        }

        double headingBeforeStop = robot.Pose.ThetaRadians;
        robot.PutCommand(new RobotCommand.Turn(0.0));

        Assert.Equal(ActiveMotion.None, robot.ActiveMotion);
        Assert.Equal(headingBeforeStop, robot.Pose.ThetaRadians, precision: 12);
        robot.Advance(Delta);
        Assert.Equal(headingBeforeStop, robot.Pose.ThetaRadians, precision: 12);
    }

    [Fact]
    public void GetSnapshot_ReportsIdleWhenNoCommand()
    {
        var robot = CreateRobot();

        CommandProgress snapshot = robot.GetSnapshot();

        Assert.False(snapshot.IsBusy);
        Assert.True(snapshot.IsReady);
        Assert.Equal(1.0, snapshot.ProgressRatio);
    }

    [Fact]
    public void GetSnapshot_ReportsProgressDuringMove()
    {
        var robot = CreateRobot();
        robot.PutCommand(new RobotCommand.Move(2.0));
        for (int i = 0; i < 10; i++)
        {
            robot.Advance(Delta);
        }

        CommandProgress snapshot = robot.GetSnapshot();

        Assert.True(snapshot.IsBusy);
        Assert.True(snapshot.ProgressRatio > 0.0);
        Assert.True(snapshot.ProgressRatio < 1.0);
    }

    [Fact]
    public void Stop_ClearsCommandAndSpeedButKeepsPose()
    {
        var robot = CreateRobot();
        robot.PutCommand(new RobotCommand.Move(5.0));
        for (int i = 0; i < 10; i++)
        {
            robot.Advance(Delta);
        }

        Pose2D poseBefore = robot.Pose;
        robot.Stop();

        Assert.Equal(ActiveMotion.None, robot.ActiveMotion);
        Assert.Equal(0.0, robot.SpeedMps);
        Assert.Equal(poseBefore, robot.Pose);
    }

    [Fact]
    public void ReconfigureMotion_AdjustsProfileWithoutLosingPosition()
    {
        var robot = CreateRobot();
        robot.PutCommand(new RobotCommand.Move(5.0));
        for (int i = 0; i < 10; i++)
        {
            robot.Advance(Delta);
        }

        double xBefore = robot.Pose.XMeters;
        robot.ReconfigureMotion(3.0, 3.0);

        Assert.Equal(xBefore, robot.Pose.XMeters, precision: 9);
        Assert.Equal(3.0, robot.LinearMotion.MaxSpeedMps);
    }

    [Fact]
    public void ExtendCurrentMove_PreservesSpeedAndExtendsTarget()
    {
        var robot = CreateRobot(maxSpeed: 1.5, acceleration: 2.0);
        robot.PutCommand(new RobotCommand.Move(1.0));
        for (int i = 0; i < 5; i++)
        {
            robot.Advance(Delta);
        }

        double speedBefore = robot.SpeedMps;
        double traveledBefore = robot.LinearMotion.TraveledMeters;

        Assert.True(robot.ExtendCurrentMove(1.0));
        Assert.Equal(speedBefore, robot.SpeedMps, precision: 12);
        Assert.Equal(traveledBefore, robot.LinearMotion.TraveledMeters, precision: 12);

        RunUntilIdle(robot);

        Assert.Equal(2.0, robot.Pose.XMeters, precision: 6);
        Assert.Equal(0.0, robot.SpeedMps, precision: 9);
    }

    [Fact]
    public void ExtendCurrentMove_WhileIdle_IsRejected()
    {
        var robot = CreateRobot();

        Assert.False(robot.ExtendCurrentMove(0.5));
    }

    [Fact]
    public void ExtendCurrentMove_RejectsInvalidDistance()
    {
        var robot = CreateRobot();
        robot.PutCommand(new RobotCommand.Move(2.0));
        robot.Advance(Delta);

        Assert.Throws<ArgumentOutOfRangeException>(() => robot.ExtendCurrentMove(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => robot.ExtendCurrentMove(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => robot.ExtendCurrentMove(double.NaN));
    }

    [Fact]
    public void Constructor_RejectsBlankRobotId()
    {
        Assert.Throws<ArgumentException>(
            () => new AgvRobot(" ", new Pose2D(0, 0, 0), 1.0, 1.0, 90.0));
    }

    [Fact]
    public void PutCommand_RejectsNull()
    {
        var robot = CreateRobot();
        Assert.Throws<ArgumentNullException>(() => robot.PutCommand(null!));
    }
}
