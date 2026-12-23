# A13 实现与调用

- 工程：`WorldSpatial.A13.csproj`（net10.0，引用 ../../Contracts/WorldSpatial.Contracts.csproj，零第三方依赖）；`SelfTest/SelfTest.csproj` 控制台自测，失败非零。命名空间 `WorldSpatial.V1.ObserverSubscriptions`。
- 公共类型：`SubscriptionCellChange`、`SubscriptionCellDelta`、`SubscriptionDiff`、`SubscriptionCellSet`、`SubscriptionSnapshot`、`SubscriptionUpdateResult`、`ICellMemberSource`、`CellMembershipChange`、`ObserverZoneBatchHandler`、`SubscriptionCellResolver`、`ObserverSubscriptionRegistry`。
- 调用约定：注册返回默认 `ObserverHandle` 表示非法视域；`UpdateObserver` 状态 `Queued` 为成功，失败返回 `InvalidHandle`/`InvalidInput` 且不变更状态；`ApplyMemberChanges` 坏实体句柄整批返回 `InvalidHandle`。批次回调在状态更新后同步触发，数组只在本次调用有效。
- 约束：单线程单写者；格成员源与存活判定为外部只读边界；成员快照/存活异常原样传播，快照读取前不修改旧状态；`RebuildObserver` 是本观察者局部回退，不扫全场。
- 证据：`evidence/author.stdout`（Release 自测 `PASS A13 SelfTest checks=160`）。
