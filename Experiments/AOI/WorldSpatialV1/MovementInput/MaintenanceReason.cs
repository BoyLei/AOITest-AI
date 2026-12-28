namespace WorldSpatial.V1.MovementInput
{
    /// <summary>同批合并后保留的空间维护原因；数值越大优先级越高，失效与生命周期原因不会被普通移动降级。</summary>
    public enum MaintenanceReason
    {
        None = 0,
        Position = 1,
        Motion = 2,
        Orientation = 3,
        Shape = 4,
        ForcedChange = 5,
        Created = 6,
        Removed = 7
    }
}
