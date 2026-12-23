# A18 实现与调用

## 新增文件

- `ICellMembershipStore.cs`：待提交/已提交成员副本的读写边界；发布层只对工作副本调用写方法，对已提交副本只调用读方法。
- `MembershipBuckets.cs`：默认的稀疏格成员集合，按完整实体身份去重，空格不保留，不保证遍历顺序。
- `SpatialPublication.cs`：发布协调者。持有世界归属、双副本引用、版本、净差日志、观察者独立游标与通知分发。
- `PublishStatus.cs` / `ObserverConsumeStatus.cs` / `ObserverConsumeResult.cs` / `PublicationNotice.cs`：提交结果、游标消费结果与通知委托。
- `WorldSpatial.A18.csproj`：net10.0 类库，仅引用冻结的 `WorldSpatial.Contracts.csproj`。

## 行为

1. `Stage(in CellDelta)` 校验实体属于当前世界/会话、槽非负、世代为正且层为已定义枚举值；失败不排队；只登记待提交序列和受影响 (格,实体) 集合，不触碰任一快照。
2. `Commit()` 在非回调期执行：按登记顺序只向工作副本写增删；以已提交副本为基准对受影响集合求净差。净差为空保留旧版本且不通知；非空时交换两份副本引用、`PublishedVersion+1`、把净差追加到有界版本日志并把净差重放到旧已提交副本（成为下一工作副本），随后逐观察者调用通知。
3. 提交中工作副本写异常：按受影响集合把工作副本恢复为与已提交副本一致，清除未发批并保留旧版本；清理也失败才标记冲突并聚合异常。版本已达 long.MaxValue 时不应用批并返回 Conflict。
4. 读取（`ReadCell`/`Contains`）只访问已提交副本：容量不足返回 Required 且不写目标，成功返回同一已发布版本；不提供全局枚举接口。
5. 观察者：`RegisterObserver` 为每个观察者建立独立游标（从注册时版本起）与可选通知；`ConsumeObserver` 只交付游标下一连续版本的净差并仅推进本人游标，容量不足不前进，断档返回 Gap 不前进，重复调用返回 UpToDate；`RebuildObserver` 仅在观察者按当前已提交版本局部重建后推进本人游标。
6. 回调期：`Commit()` 立即返回 Reentrant 且不消费已排队写入；`Stage` 正常排队到下一事务；`AbortPending()` 只清下一事务排队；单个观察者通知抛异常不阻止其他观察者收到同版通知，首个异常在分发后原样抛出，发布状态与版本不回滚。

## 明确不做

未更改 `Contracts/` 或其他模块；未引入线程/协程/定时器；未实现观察者区带归约、时间轮、几何精判或完整拷贝。既有 A04/A01 源码保持原样。
