namespace WorldSpatial.V1.Publication;

/// <summary>观察者按自身游标消费净成员变化的完成情况。</summary>
public enum ObserverConsumeStatus
{
    UpToDate,
    Delivered,
    InsufficientCapacity,
    Gap,
    InvalidObserver
}
