namespace RobotSim.Core.Simulation;

/// <summary>手动键按下时的处理结果。</summary>
public enum ManualInputPressResult
{
    // A missing result must not look accepted.
    Accepted = 1,
    Duplicate = 2,
    BlockedByActiveAction = 3,
}

/// <summary>
/// 手动控制的键位状态：物理按住集合与唯一生效动作分开维护。
/// </summary>
/// <remarks>
/// 该类型不发送命令，也不接触机器人。它只保证输入状态在重复 KeyDown、
/// 多键互斥、命令失败和失焦释放时保持一致，使 VIEW 的输入生命周期可独立测试。
/// </remarks>
public sealed class ManualControlInputState
{
    private readonly HashSet<ManualControlAction> _held = new();

    public ManualControlAction? ActiveAction { get; private set; }

    public bool IsHeld(ManualControlAction action) => _held.Contains(action);

    public ManualInputPressResult TryPress(ManualControlAction action)
    {
        ValidateAction(action);
        if (!_held.Add(action))
        {
            return ManualInputPressResult.Duplicate;
        }

        if (ActiveAction is { } active && active != action)
        {
            return ManualInputPressResult.BlockedByActiveAction;
        }

        ActiveAction = action;
        return ManualInputPressResult.Accepted;
    }

    /// <summary>命令未成立时撤销生效权，但保留物理键按下状态以等待真实 KeyUp。</summary>
    public void Deactivate(ManualControlAction action)
    {
        ValidateAction(action);
        if (ActiveAction == action)
        {
            ActiveAction = null;
        }
    }

    /// <summary>处理一次 KeyUp；返回该动作此前是否确实处于生效状态。</summary>
    public bool TryRelease(ManualControlAction action, out bool wasActive)
    {
        ValidateAction(action);
        wasActive = ActiveAction == action;
        if (wasActive)
        {
            ActiveAction = null;
        }

        return _held.Remove(action);
    }

    /// <summary>失焦、切车或场景替换时释放全部输入及其生效权。</summary>
    public IReadOnlyList<ManualControlAction> ReleaseAll()
    {
        if (_held.Count == 0)
        {
            ActiveAction = null;
            return Array.Empty<ManualControlAction>();
        }

        ManualControlAction[] released = _held.OrderBy(action => (int)action).ToArray();
        _held.Clear();
        ActiveAction = null;
        return released;
    }

    private static void ValidateAction(ManualControlAction action)
    {
        if (!Enum.IsDefined(typeof(ManualControlAction), action))
        {
            throw new ArgumentOutOfRangeException(
                nameof(action),
                action,
                "手动控制动作必须是已定义值。");
        }
    }
}
