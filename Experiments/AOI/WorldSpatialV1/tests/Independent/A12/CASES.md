# A12 / M06-T 逐实体到期与撤签独立功能 oracle（Fish-only）

从 `Independent.csproj` 直接引用 A12。所有业务操作只走真实 `EntityDueBook` 的公开入口。构造时固定 `FishMMO=1`，标识固定为 `fishmmo-timerwheel-1155a0dee2f9`。测试侧仅通过反射读取 `scheduler` 与 `wheel` 以核对实际类型、同一实例及物理增长，调用原轮的只读属性和 `TryGetDue`。不写内部状态，不启用产品测试钩子。预期时刻、实体和运动版本由手算给定，票据和修订从首次真实签发保存并跨操作比较。

## 独立真值与判定方法

- 时标手工给定：甲 80、乙 200；79 无到期、80 仅甲、200 仅乙或甲新票与乙同刻全到；预约 due 由测试输入决定，期望值不由产品 tick 或边界函数反推。
- 集合真值按稳定句柄 (Slot, Generation) 与输入 due/motion 排序比较；同刻不假设绝对顺序，同时核对未重复、未遗漏、due 不被积压改写。
- 独立模型只使用公开 API 契约：句柄所属世界会话、世代水位、运动版本单调与同版本不放宽、撤销/停放无票、立即到期不后推、容量不足不写入不丢弃、同一轮增长与重签不丢未领回执。
- A09 边界输入直接由真实 `BoundaryPredictor.Predict` 计算 499/79 的 `NextCheckTick`，期望值由 A09 手算已知值固定（Proven/499/499 与 Proven/79/79），随后仅经公开 `Arm(handle, motionRevision, BoundaryResult)` 接入。

## 正向覆盖

| 场景 | 手算真值/观察点 |
| --- | --- |
| M06-T 时间线 | 0→79 无；80 只甲；80 后重签甲到 200，199 无，200 甲新票与乙同刻全部到达；重复 200 为空；以 (Slot,Generation) 与 slot 0/1 期望核对 |
| 同版本不可延后 | 同运动版本 due 变晚/相等返回 Unchanged 且票/修订不变；同版本可提前收紧重签新票；旧运动版本 StaleMotion；新运动版本可延后并换票 |
| 撤签重签 | 撤销后不再持有预约，旧 due 120 无投递，重复撤销 NotFound；重新 Arm 得新票与新修订，150 到期仅新票 |
| 已到立即交付 | due==NowTick 与 due<NowTick 都进入立即到期（无后端票），DrainDue 立即交付且保留原 due |
| 跨会话错票 | 跨会话（不同 WorldId/SessionId，同 Slot/GEN）Arm/Cancel/Park 全部 InvalidHandle；本世界同槽预约不受影响且仍按 60 交付 |
| 同槽重生 | 初始预留 1，原轮从 1 增长到 2，最终只留 1 项。gen1 due 100 由同槽 gen2 due 120 自动撤票；gen1 Arm/Cancel/Park 均 StaleGeneration 且 gen2 保留；100 不触发旧代，120 只交 gen2 |
| 静止唤醒 | Park 后无票无周期到期，260/500 静默；重新 Arm 得新票，560 准确交付 |
| 容量不足原子不丢 | 5 实体同刻 50，目标长度 3 返回 InsufficientCapacity/Required=5/Written=0/Remaining=5 且目标槽位保持哨兵；长度 5 一次性全量取回 5 个实体、修订与 due 完整；再次取为空 |
| 调度器容量 | 预留 2，X/Y 占满两槽，Z 使原轮增长到 4。三张 Scheduled 物理票均已签发且互异，原两槽、快照和时钟不变。仅撤销 X，重复预约 Z 得 Unchanged 和相同票。89 空、90 仅 Y、99 空、100 仅 Z，原修订交付，拒收数为零，复取为空 |
| 积压跳跃 | 0 直接 AdvanceTo 250，30/70/110 三项全部交付并保留原 due 30/70/110；新增 300 票只交一次 |
| 同刻峰值 | 36 实体同刻 50，全部 36 项一次取全、修订与 due 全匹配、无重复（覆盖内部超过 32 的循环抓取） |
| 增长与待取 | P/Q/R 在 80/90/200 到期，R 触发原轮增长。100 短缓冲保留 P/Q，原参数重试 R，票据与修订不变。150 一次取回 P/Q 原到期与修订，199 空，200 仅交 R，复取为空 |
| 到期时重签 | U(150) 已到未领时，仅撤销并按原期限重签 V(250)。V 换票、修订递增，U 仍持原票，当刻领取 U 原修订。249 空，250 仅交 V 新修订，复取为空 |
| A09 边界接入 | 手算 499 与 79：Arm 后 due 分别 499/79；78 无、79 只交 79 实体、498 无、499 只交 499 实体 |

## 旧证据与变更对照

基线 `12238946e35d5d7e0ce9dcf27e11748fdddec66a` 的 `evidence/none.stdout.jsonl` 有 290 个不同 ID，`ref.*`、`fish.*` 各 145。历史 Reference 整臂退休。运行器固定旧回执 SHA-256，并用其中的清洁日志摘要核对旧真值。沿用 136 个 Fish ID 和全部对应期望字符串，替换以下 9 项，新增 14 项，每臂严格 159 项。下表省略共同前缀 `fish.`。

| 旧 ID | 新 ID | 变更原因 |
| --- | --- | --- |
| schedulerCapacity.thirdConflict | schedulerCapacity.thirdScheduled | 初始预留允许增长，第三项真签发 |
| schedulerCapacity.thirdNotHeld | schedulerCapacity.allHeld | 三项并存并保持原票 |
| schedulerCapacity.retry | schedulerCapacity.retryUnchanged | Z 已持票，幂等重试 |
| fallback.futureSummary | growth.pendingState | 重建统计退休，检查时钟、持有量、原轮容量和重试状态 |
| fallback.providerKind | growth.sameProvider | 切换退休，检查同一 Fish 和轮 |
| fallback.replacesTickets | growth.originalTicket | 强制换票退休，R 应保持整张原票 |
| fallback.overdueSummary | rearm.atDue | 重建统计退休，检查 U 未丢、V 实际撤签与再签 |
| fallback.overdueProvider | rearm.sameProvider | 切换退休，到期时仍使用同一 Fish 和轮 |
| fallback.overdueNotDelayed | rearm.originalDueRevision | U 的原 due 与修订都必须保留，旧重建会增加修订 |

沿用的 18 个 `fish.fallback.*` 仅为历史断言名。它们继续核对预约状态、原到期、待取集合、当前票修订、显式重签 V 换票、到期交付和复领为空。没有回退调用。另 14 项覆盖枚举、同槽重生增长、实际轮槽与签发、取消隔离、精确领取。逐项清单见回执 `migration` 和运行器 `ADDED`。

原切换行为的删除由既有编译拒绝证据覆盖，本入口不重跑。D01 [ad2be79](../A11GrowthD01/CASES.md) 的 LegacyEnum、LegacyFactory、LegacyId 为 CS0117，LegacyType 为 CS0246。D02 [e136f47](../A11GrowthD02/CASES.md) 的 LegacyBook、LegacyHost、LegacyFacade 为 CS1061，LegacyResult、LegacyStatus 为 CS0246。

## 可撤故障

正常路径直通。每个负控须退出 3，命中下列精确目标（补 `fish.` 前缀）并且整组红项完全相符。`oracle()` 按旧回执的 Fish 红项和新时序增减连带红项。例如忽略撤销会让 X 在 89 时被领走，已签发的 Z 仍应到期。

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
| growth-delays-due | 原 fallback-delays-due，错误地提高 R 运动版本并推迟 50 | fallback.futureDueUnchanged |
| rearm-drops-overdue | 原 fallback-drops-overdue，重试或重签时提前取走 P/Q 或 U 并弃领 | fallback.overdueDeliveredAtNow |
| growth-reissues-ticket | 原 fallback-wrong-provider 的切换意图退休，仅检验不应替换的 R 被真实撤销重签 | growth.originalTicket |

## 执行与证据

AOITest-AI（`git@github.com:BoyLei/AOITest-AI.git`）本地 checkout，Python 3.10+ 与 .NET 10 SDK。仓库根目录运行以下命令，将末尾路径换成作业目录下尚不存在的子目录。Windows 可用 `py -3` 和本机路径。

```sh
python3 Experiments/AOI/WorldSpatialV1/tests/Independent/A12/run.py --output-dir /path/to/job/A12-run-01
```

- 根据脚本位置定位源树。拒绝已有目录及本套件内的路径。失败保留现场，修复后用新名称。不会自动清理、改配置、拉取或发布。仅运行本套件，构建使用本机 SDK 和项目引用，关闭 NuGet 审计。
- 先核对 MSBuild Release 的 ProjectReference 和 Compile。Independent → A12 → Contracts、A09、A11，A09 → Contracts。A11 包含链接的 M1 DeadlineContract 与原版 Fish TimerWheel。自测及已删文件不参与。全新构建后比对五个目标 DLL 与运行目录中的副本，再以同一 Independent.dll 运行 none 和 12 个负控。
- `receipt.json` 记录参数、退出码、源码和 DLL 摘要、迁移、各臂红项和原始日志摘要。成功为进程 0、none 退出 0 且零红、全部负控精确命中。每臂严格校验唯一 ID、期望、实际相等性、布尔结果、尾行结构和计数。未知故障由 DLL 拒绝并退出 2。原始 stdout、stderr 与构建留在指定目录。
- 本入口不运行作者 SelfTest、其他卡、性能或 Unity。套件作者自查不代表独立验收。
