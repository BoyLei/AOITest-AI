namespace WorldSpatial.V1.Publication;

/// <summary>单观察者消费一次的结果；游标只属于该观察者，容量不足时不前进也不改写目标。</summary>
public readonly record struct ObserverConsumeResult
{
    public ObserverConsumeResult(ObserverConsumeStatus status, long cursorBefore, long cursorAfter, long version, int required, int written)
    {
        Status = status;
        CursorBefore = cursorBefore;
        CursorAfter = cursorAfter;
        Version = version;
        Required = required;
        Written = written;
    }

    public ObserverConsumeStatus Status { get; }

    public long CursorBefore { get; }

    public long CursorAfter { get; }

    public long Version { get; }

    public int Required { get; }

    public int Written { get; }
}
