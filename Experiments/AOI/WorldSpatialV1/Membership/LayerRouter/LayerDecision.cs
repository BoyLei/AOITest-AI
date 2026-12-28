namespace WorldSpatial.V1.Membership.LayerRouter;

/// <summary>一次覆盖应用或移除后的路径、变更数量与版本；失败时旧登记保持不变。</summary>
public readonly record struct LayerDecision
{
    /// <summary>用一次路由更新的结果字段构造决策结果。</summary>
    public LayerDecision(
        long version,
        LayerRouteStatus status,
        DynamicRoute route,
        bool routeChanged,
        int fineCellCount,
        int coarseCellCount,
        int addedCells,
        int removedCells)
    {
        Version = version;
        Status = status;
        Route = route;
        RouteChanged = routeChanged;
        FineCellCount = fineCellCount;
        CoarseCellCount = coarseCellCount;
        AddedCells = addedCells;
        RemovedCells = removedCells;
    }

    /// <summary>更新后的成员索引版本；拒绝或无变化时保持原版本。</summary>
    public long Version { get; init; }

    /// <summary>本次调用结果类别。</summary>
    public LayerRouteStatus Status { get; init; }

    /// <summary>本次生效路径；失败时为既有路径或 None。</summary>
    public DynamicRoute Route { get; init; }

    /// <summary>本次是否在两个已登记路径间迁移或移除既有路径。</summary>
    public bool RouteChanged { get; init; }

    /// <summary>输入实际覆盖去重后的细格数。</summary>
    public int FineCellCount { get; init; }

    /// <summary>同一实际覆盖映射得到的完整粗格数。</summary>
    public int CoarseCellCount { get; init; }

    /// <summary>本次实际写入反向桶的成员增次。</summary>
    public int AddedCells { get; init; }

    /// <summary>本次实际从反向桶移除的成员次。</summary>
    public int RemovedCells { get; init; }

    /// <summary>按属性顺序解构本次路由决策。</summary>
    public void Deconstruct(
        out long version,
        out LayerRouteStatus status,
        out DynamicRoute route,
        out bool routeChanged,
        out int fineCellCount,
        out int coarseCellCount,
        out int addedCells,
        out int removedCells)
    {
        version = Version;
        status = Status;
        route = Route;
        routeChanged = RouteChanged;
        fineCellCount = FineCellCount;
        coarseCellCount = CoarseCellCount;
        addedCells = AddedCells;
        removedCells = RemovedCells;
    }
}
