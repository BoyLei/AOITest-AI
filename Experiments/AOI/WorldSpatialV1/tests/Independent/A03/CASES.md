# A03 / M01坐标合并＋F05失效 — 独立功能 oracle

目标：验证真实 `WorldSpatial.V1.MovementInput.MovementInputStore` 把有序的写位姿/尺寸/强制变更/生命周期归并成「每个稳定身份至多一项待维护、优先原因与最新真实值」，不以作者自测或替身世界替代。

## 外部真值与边界

`Oracle` 仅由测试命令流自算已发布快照、最新真实值、待维护原因和首次写入顺序；不读取产品的 `PendingCount`、`GetPending`、`TryGetPublished` 或 `TryGetLatest` 来推导期望。原因优先级按语义独立定表：普通坐标 < 运动计划 < 朝向 < 体型 < 强制失效 < 创建/注销生命周期；同槽两代以完整 `(Owner, Slot, Generation)` 分别建键。业务 ID 反查、默认/越界/非法句柄、版本推进、事务提交与撤销均按 A00 契约与 design/06 核对。

覆盖范围：
- 同实体三写仅一待办、静止零写；发布前只读上一完整快照，工作区读最新值；`TryCopyPending` 容量不足不改目标。
- `SetPosition` 与 `SetMotion` 职责分离：普通坐标写推进姿态版本并保留原计划/原因；`SetMotion` 只替换计划、不改坐标/姿态版本/体型；`InvalidateMotion` 清除计划并登记最高优先级的 `ForcedChange`，后续普通移动不降级也不恢复计划。
- 失效与生命周期原因优先：升序与降序混合写入、创建后同批移动、注销后旧代全部写入被拒且不改待办。
- 同槽两代不合并：旧代 `Removed` 与新代 `Created` 并存，旧代写入、跨世界/跨会话/伪造柄均拒；发布前后业务 ID 反查与视图隔离。
- 同一事务往返（1→2→1）仍登记一次并推进姿态版本；同值写、连续两个发布批次均不吞；`AbortPending` 恢复已发布值且不回收已发代次。
- 非有限坐标、非单位四元数、非法体型、非法运动计划、非法创建与句柄优先于输入校验。

## 负控（可撤故障注入）

`Subject` 在真实产品写入边界注入故障；`none` 完全直通，不构造替身世界。每个故障必须使独立断言以退出码 3 命中指定断言，证明 oracle 能红而不只是通过：

| 故障 | 模拟的失效 | 必须命中的断言 |
| --- | --- | --- |
| `raw-sequence` | 回退边界：消耗完整变更序列而非批内合并 | `merge.three.one` |
| `position-clears-plan` | `SetPosition` 误清运动计划 | `distinct.position.keeps.plan` |
| `motion-writes-pose` | `SetMotion` 误写坐标/姿态 | `distinct.motion.keeps.pose` |
| `ignore-invalidate` | 强制失效被吞 | `forced.plan.cleared` |
| `latest-reason` | 后写覆盖优先原因，失效被降级 | `priority.forced.final` |
| `merge-generations` | 按槽号而非世代合并待办 | `gen.old.pending.reason` |
| `swallow-roundtrip` | 同事务往返被净零吞掉 | `roundtrip.published.version` |
| `swallow-cross-boundary` | 跨发布边界清标记不发布 | `boundary.first.published.version` |
| `abort-commits` | 撤销误提交 | `abort.restored.position` |
| `publish-staged-early` | 发布视图泄漏未提交值 | `merge.published.unchanged.state` |

## 执行与证据

- `dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A03/Independent.csproj -c Release`（无参数即 `none`）
- `python3 Experiments/AOI/WorldSpatialV1/tests/Independent/A03/run.py` 复跑 clean 与全部负控，写 `evidence/*.stdout.jsonl`、`evidence/*.stderr.txt`、`evidence/receipt.json`。
- 非目标：不测格登记、预测、观察者通知、Unity 资源或性能；产品错误交回实现方，本席不改产品。
