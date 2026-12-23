# A14 实现与调用

- 工程：`WorldSpatial.A14.csproj`（net10.0，引用 ../../Contracts/WorldSpatial.Contracts.csproj 与 ../Subscriptions/WorldSpatial.A13.csproj，零第三方依赖）；`SelfTest/SelfTest.csproj` 控制台自测，失败非零。命名空间 `WorldSpatial.V1.ObserverChanges`。
- 公共类型：`MemberBand`、`MemberFlowKind`、`MemberDispatchStatus`、`CellMemberDelta`、`ICellSnapshotSource`、`LocalMemberRelation`、`ObserverMemberChange`、`ObserverLocalSnapshot`、`ObserverMemberFlowHandler`、`ObserverSubscriptionUpdate`、`ObserverChangeDispatcher`。
- 调用约定：`PublishVersion` 等价 `ApplyVersion` 空订阅更新；`ApplyVersion` 同批合并净成员差与订阅更新，仅出一条每观察者净局部成员流；`RegisterObserver`/`UpdateSubscription` 用于同版本首订/纯订阅变化；`UpdateSubscription` 的 diff 可选但提供时必须与旧新 V/U 完全一致；回调`MemberFlow`只读借用、同步触发，重入写返回`Reentrant`；快照读取异常原样传播且发生前不改状态。
- 证据：`evidence/author.stdout`（Release 自测 `PASS A14 SelfTest checks=182`），含 O02 格4 同拍换带与成员变化补例。
