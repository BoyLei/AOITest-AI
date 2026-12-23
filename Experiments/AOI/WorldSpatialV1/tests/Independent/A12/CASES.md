# A12 / M06-T逐实体到期与撤签 — 非作者独立功能 oracle

目标：黑盒调用真实 `EntityDueBook`，在同一脚本中分别使用 Reference 与 FishMMO 两个真实 A11 后端，各自对照独立手算/集合时序真值，不互为唯一真值。测试不读取产品内部状态；仅通过公开方法、结果值、坐标/实体集合与时序断言。

## 独立真值与判定方法

- 时标手工给定：甲 80、乙 200；79 无到期、80 仅甲、200 仅乙或甲新票与乙同刻全到；预约 due 由测试输入决定，期望值不由产品 tick 或边界函数反推。
- 集合真值按稳定句柄 (Slot, Generation) 与输入 due/motion 排序比较；同刻不假设绝对顺序，同时核对未重复、未遗漏、due 不被积压改写。
- 独立模型只使用公开 API 契约：句柄所属世界会话、世代水位、运动版本单调与同版本不放宽、撤销/停放无票、立即到期不后推、容量不足不写入不丢弃、参考回退不延后安全边界。
- A09 边界输入直接由真实 `BoundaryPredictor.Predict` 计算 499/79 的 `NextCheckTick`，期望值由 A09 手算已知值固定（Proven/499/499 与 Proven/79/79），随后仅经公开 `Arm(handle, motionRevision, BoundaryResult)` 接入。

## 正向覆盖

| 场景 | 手算真值/观察点 |
| --- | --- |
| M06-T 时间线 | 0→79 无；80 只甲；80 后重签甲到 200，199 无，200 甲新票与乙同刻全部到达；重复 200 为空；两后端均以 (Slot,Generation) 与 slot 0/1 期望核对 |
| 同版本不可延后 | 同运动版本 due 变晚/相等返回 Unchanged 且票/修订不变；同版本可提前收紧重签新票；旧运动版本 StaleMotion；新运动版本可延后并换票 |
| 撤签重签 | 撤销后不再持有预约，旧 due 120 无投递，重复撤销 NotFound；重新 Arm 得新票与新修订，150 到期仅新票 |
| 已到立即交付 | due==NowTick 与 due<NowTick 都进入立即到期（无后端票），DrainDue 立即交付且保留原 due |
| 跨会话错票 | 跨会话（不同 WorldId/SessionId，同 Slot/GEN）Arm/Cancel/Park 全部 InvalidHandle；本世界同槽预约不受影响且仍按 60 交付 |
| 同槽重生 | gen1 due 100 由同槽 gen2 due 120 自动撤票；gen1 Arm/Cancel/Park 均 StaleGeneration 且 gen2 保留；100 不触发旧代，120 只交 gen2 |
| 静止唤醒 | Park 后无票无周期到期，260/500 静默；重新 Arm 得新票，560 准确交付 |
| 容量不足原子不丢 | 5 实体同刻 50，目标长度 3 返回 InsufficientCapacity/Required=5/Written=0/Remaining=5 且目标槽位保持哨兵；长度 5 一次性全量取回 5 个实体、修订与 due 完整；再次取为空 |
| 调度器容量 | 容量 2 时第 3 实体 Conflict 且旧预约保留；撤销释放后重试成功；各实体按 90/100 到期 |
| 积压跳跃 | 0 直接 AdvanceTo 250，30/70/110 三项全部交付并保留原 due 30/70/110；新增 300 票只交一次 |
| 同刻峰值 | 36 实体同刻 50，全部 36 项一次取全、修订与 due 全匹配、无重复（覆盖内部超过 32 的循环抓取） |
| 切回参考（未来+待取） | 容量不足保留 80/90 两项后 fallback：未来 R(200) 重建新票且 due 不变，ProviderKind/Id 为 Reference；150 取回待取两项原值，200 仅交 R 且修订为新票修订 |
| 切回参考（已到立即项） | now=150 未取时回退：结果 AppointmentCount=2/TicketCount=1/ImmediateCount=1；U(150) 立即取回且 due 仍为 150 不延后；V(250) 新票且 250 交付 |
| A09 边界接入 | 手算 499 与 79：Arm 后 due 分别 499/79；78 无、79 只交 79 实体、498 无、499 只交 499 实体 |

## 可撤故障注入（同脚本运行；故障仅在测试外壳模拟，不修改产品）

每个故障都必须使 Reference 与 FishMMO 两臂均以退出码 3 命中其指定红项（ID 带 ref./fish. 前缀）：

| 故障名 | 模拟失效 | 必须命中的红项 |
| --- | --- | --- |
| drop-due | 到期批漏掉第一项 | m06t.a80.onlyA |
| drop-same-tick-200 | 同刻新票 200 被吞 | m06t.sameTick.bothArrive |
| ignore-cancel | 撤签只回报成功却未撤票 | cancel.removesAppointment |
| delay-same-motion | 同运动版本被错误放宽延后 | sameMotion.laterUnchanged |
| drop-immediate | 已到立即项被推迟到下 tick | immediate.drainedNow |
| accept-foreign | 跨会话错票被错误受理 | crossSession.rejected |
| rebirth-ignores-generation | 旧代撤销误删同槽新代 | rebirth.oldCancelLeavesNew |
| park-keeps-due | 静止停放仍保留到期票 | park.noAppointment |
| drain-truncates | 容量不足时截断并写部分目标 | capacity.insufficientAtomic |
| fallback-delays-due | 回退重建延后未来安全边界 | fallback.futureDueUnchanged |
| fallback-drops-overdue | 回退丢失已到期立即项 | fallback.overdueDeliveredAtNow |
| fallback-wrong-provider | 回退未切参考/未换新票 | fallback.replacesTickets |

## 执行与证据

- `dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A12/Independent.csproj -c Release`
- `python3 Experiments/AOI/WorldSpatialV1/tests/Independent/A12/run.py` 依次运行 none 与 12 个负控，写 `evidence/<arm>.stdout.jsonl`、`.stderr.txt`、`receipt.json`（含 productSha、suiteSha、逐臂退出码/计数/红项/哈希）。
- 非目标：不替代 A23 正式装配、不测试 A10 安全期签发、不发观察者事件、不测 Unity 资源或性能。
