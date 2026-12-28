# A13 单卡方案：观察者独立 V/U 与订阅差

依赖 A00 契约（WorldSpatial.Contracts），仅实现 Observers/Subscriptions 模块，不修改公共契约或旧源码。

## 范围与职责

- 观察者标识与生命周期：`ObserverSubscriptionRegistry` 按 `WorldSession` 分配独立 `ObserverHandle`，槽位可复用但世代递增；`RemoveObserver` 销毁只清本方 V/U、格成员缓存和实体记录，旧柄永久失效；`RegisterObserver` 重建新世代。首订快照为基线，不发净变化批次。
- 互斥 V/U 解析：`SubscriptionCellResolver.TryResolveView` 用契约闭合格约定把 `ViewSpec` 两闭合矩形解析为候选格，可选 `IViewFootprint` 过滤 Outside；`ResolveKnownSets` 对已知格集合去重并执行 V 优先；U 始终排除 V。
- 订阅差：`UpdateObserver` 比较旧新 V/U，只列 `SubscriptionDiff` 六类变化（Enter/Leave Visible/Preload、V↔U），按层/X/Z 排序。相同格集合零格读、零版本变化、零批次；进入格才向 `ICellMemberSource` 读成员；离开格用本方缓存移除；V↔U 只改计数类别，不制造短暂 Hidden。
- 独立区带：每观察者只持本方可见/预载命中数与每订阅格成员集合，没有全局可见位。`GetState`/批读只读本方：失效或异世界/死体 NotFound，有效无记录 Hidden，命中 V 为 Visible，否则命中 U 为 Preload；`GetVisible`/`GetPreload` 与单查一致，容量不足返回 Required 且不写调用方缓冲。
- 成员变化：`ApplyMemberChanges` 只驱动订阅该格的观察者，按本方格缓存去重 ADD/DELETE，单次调用内按批初/批末比较净区带，每个有净变化观察者最多一条 `BatchCommitted` 批次；Visible→Visible 不通知。坏句柄整批拒绝。
- 回退边界：`RebuildObserver` 只重读本观察者当前 V/U 格并从一致快照重建本方记录，不扫全场/其他观察者，失败前不破坏旧态。

## 最短调用链

```text
ViewSpec/known cells -> SubscriptionCellResolver -> next V/U
old V/U vs next -> SubscriptionDiff -> read only entering cells -> adjust own hits/counts
own hits -> Zone (Visible/Preload/Hidden/NotFound) -> GetState / GetVisible / GetPreload
member deltas -> subscribed observers only -> net ZoneChange batch
failure/version break -> RebuildObserver(observer) -> re-read own V/U only
```

## 验收（SelfTest，160 检查）

O01 双观察者 0–4 格序列及注册顺序交换；O02 静止零格读、离1入4只读进入格、V↔U 缓存转换无瞬时 Hidden、同拍往返零通知、未订阅格无影响；V 优先、反向订阅、同格多观察者、跳切、销毁/重建、有效无记录 Hidden/无效 NotFound、批读与单查一致及容量不足不改缓冲、局部重建仅读本方格、非法输入不改变状态。
