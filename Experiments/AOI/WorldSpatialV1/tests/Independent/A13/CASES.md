# A13 独立验收：观察者独立 V/U 与订阅差（O01/O02）

本套用例自建集合真值 `TruthModel`，只由输入矩形/已知格集合与自维护世界成员推导期望 V/U、六类订阅差、进入格读集合、区带与批读结果，不引用产品解析或差量算法；不沿用作者自测签名，不修改产品。

## 外部真值与边界

- 真值来源：`Docs/WorldSpatialV1/architecture.md` §2/§4/§5、`design/18.md`、`design/19.md`、`plan/test-design.md` O01/O02、`plan/C2.md` A13、`Contracts/CONTRACT.md`。
- 固定边界：V/U 互斥且 V 优先；闭合矩形格包含上下界极值；只读取进入格成员、同格集合零格读；V↔U 改计数类别且不产生瞬时 Hidden；静止成员变化只驱动订阅该格的观察者，不在热实体挂全局可见位；销毁旧柄永久失效、同槽重生新世代；有效无记录 Hidden、无效/死体 NotFound；批读容量不足返回 Required 且不改调用方缓冲；非法输入整批不改变状态。
- 最短调用链：`ViewSpec/known cells → SubscriptionCellResolver → SubscriptionDiff → CountingCellSource.ReadCell(仅进入格) → ObserverSubscriptionRegistry.GetState/GetVisible/GetPreload`；`ApplyMemberChanges → 仅受影响观察者 BatchCommitted`。

## 命令与结果

- 正常臂：`dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A13/Independent.csproj -c Release` → 退出码 0，287 断言，0 失败。
- 负控臂 7 个，均退出码 3 且命中预期红项与 `negativeControl.<fault>.triggered`；原始逐条断言在 `evidence/`。

| 负控 | 预期红项 | 注入行为（测试侧） |
| --- | --- | --- |
| omit-diff | O02.diff.count | 视域更新时退回旧 V/U，不产生订阅差 |
| rescan-static | O02.staticZeroRead | 静止视域更新后强制局部全量重建 |
| double-read-entering | O02.readLog.beforeVU | 进入格更新后额外重建多读格子 |
| ignore-validation | invalid.batchAtomic | 越过坏句柄整批拒绝 |
| ignore-v-priority | resolver.vPriority | 交换 V/U 输入使 U 优先 |
| stale-observer | A3.destroyOldHandle | 用存活观察者柄替代已销毁柄 |
| cross-observer-leak | A3.isolation | 向未订阅观察者格注入额外成员变化 |

## 未验证项

- 仅覆盖 A13 单世界单粗层订阅模块；未验证真实世界事务、Large 后端、精确裁剪、Unity 表现或跨卡集成（属其他卡）。
- 负控通过测试侧入口注入，未直接改写产品源码；产品源码与 `622ca35cada45fe75fd1d14f07e05f4ed8f693a3` 逐文件一致。
