namespace WorldSpatial.V1.Publication;

/// <summary>一次提交尝试的结果；未发布的变化不改写已可读版本。</summary>
public enum PublishStatus
{
    Published,
    Unchanged,
    Reentrant,
    Conflict
}
