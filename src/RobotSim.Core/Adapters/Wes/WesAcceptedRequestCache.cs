namespace RobotSim.Core.Adapters.Wes;

public enum WesAcceptedRequestLookupStatus
{
    NotFound = 0,
    Match = 1,
    IdentityMismatch = 2,
}

/// <summary>
/// 有界的进程内已受理结果缓存；结果与请求身份在同一键条目中原子维护。
/// </summary>
/// <remarks>
/// 调用方负责串行化访问。缓存淘汰只删除条目和对应队列键，不允许出现
/// “结果存在但身份缺失”的中间状态。
/// </remarks>
public sealed class WesAcceptedRequestCache
{
    private readonly int _capacity;
    private readonly Dictionary<string, Entry> _entries =
        new(StringComparer.Ordinal);
    private readonly LinkedList<string> _leastRecentlyUsed = new();

    public WesAcceptedRequestCache(int capacity)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(capacity),
                capacity,
                "WES 已受理缓存容量至少为 1。");
        }

        _capacity = capacity;
    }

    public int Count => _entries.Count;

    public WesAcceptedRequestLookupStatus TryGet(
        string requestKey,
        string requestIdentity,
        out WesCommandExecutionResult? result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestIdentity);
        if (!_entries.TryGetValue(requestKey, out Entry? entry))
        {
            result = null;
            return WesAcceptedRequestLookupStatus.NotFound;
        }

        if (!string.Equals(
                entry.RequestIdentity,
                requestIdentity,
                StringComparison.Ordinal))
        {
            result = null;
            return WesAcceptedRequestLookupStatus.IdentityMismatch;
        }

        result = entry.Result;
        if (entry.OrderNode is { } orderNode)
        {
            _leastRecentlyUsed.Remove(orderNode);
            _leastRecentlyUsed.AddLast(orderNode);
        }

        return WesAcceptedRequestLookupStatus.Match;
    }

    public WesCommandExecutionResult Remember(
        string requestKey,
        string requestIdentity,
        WesCommandExecutionResult result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestIdentity);
        ArgumentNullException.ThrowIfNull(result);
        WesCommandResultValidation.Validate(result);
        if (!result.Accepted)
        {
            throw new ArgumentException(
                "WES 已受理缓存只能保存成功受理结果。",
                nameof(result));
        }

        if (_entries.TryGetValue(requestKey, out Entry? existing))
        {
            if (!string.Equals(
                    existing.RequestIdentity,
                    requestIdentity,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"WES 请求 {requestKey} 的身份在缓存中发生变化。");
            }

            return existing.Result;
        }

        if (_entries.Count >= _capacity)
        {
            LinkedListNode<string>? oldest = _leastRecentlyUsed.First;
            while (oldest is not null &&
                   !_entries.ContainsKey(oldest.Value))
            {
                LinkedListNode<string>? next = oldest.Next;
                _leastRecentlyUsed.Remove(oldest);
                oldest = next;
            }

            if (oldest is null ||
                !_entries.Remove(oldest.Value))
            {
                throw new InvalidOperationException(
                    "WES 已受理缓存达到容量但没有可淘汰键。");
            }

            _leastRecentlyUsed.Remove(oldest);
        }

        var orderNode = new LinkedListNode<string>(requestKey);
        _leastRecentlyUsed.AddLast(orderNode);
        _entries[requestKey] = new Entry(
            requestIdentity,
            result,
            orderNode);
        return result;
    }

    public void Clear()
    {
        _entries.Clear();
        _leastRecentlyUsed.Clear();
    }

    private sealed class Entry(
        string requestIdentity,
        WesCommandExecutionResult result,
        LinkedListNode<string> orderNode)
    {
        public string RequestIdentity { get; } = requestIdentity;

        public WesCommandExecutionResult Result { get; } = result;

        public LinkedListNode<string> OrderNode { get; } = orderNode;
    }
}
