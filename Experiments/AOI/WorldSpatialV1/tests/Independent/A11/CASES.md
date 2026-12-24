# A11 / M06-P — 唯一真实 FishMMO 后端黑盒预言机

## 最短调用链与职责

`Independent.csproj` → `Program.Main`（独立 M1 脚本、数学期望预言机、可撤负控）→ `ProviderAdapter`（薄适配，包裹 `DeadlineProviders.Create(DeadlineProviderKind.FishMMO, …)` 返回的真实 `FishMMODeadlineScheduler`）→ M1 `DeadlineContract` 与上游 `TimerWheel` → JSONL 断言、退出码 0/3。

- `OracleWorld`：独立数学真值，只用符号票号、归属、到期时刻与受理序维护待办列表，按 `(DueTick, Sequence)` 推导投递与 `moreDue`；不读产品堆、轮或票据字段，也不以产品实际输出充当期望。
- `Runner`：同步驱动预言机与真实后端，把不透明 `DeadlineTicket` 登记为世界前缀符号票（如 `w:3`、`A:1`、`B:1`），逐项比较 M1 操作结果。投递项按票据全等反查符号票，票据被替换会显示为 `UNKNOWN`。
- `ProviderAdapter`：正常档完全转发；负控档仅在隔离场景注入一个明确缺口，证明本预言机能检出该类缺陷。负控不是产品变体，未修改产品。

## 现行基线与编译闭包（binding schema 2）

- 基线提交 `04b2634ad034d471512994539f553a24f6eed5d0`。`binding.json` 的 `compileClosure` 是 `WorldSpatial.A11.csproj` 实际编译的 6 个叶：`DeadlineProviderKind.cs`、`DeadlineProviders.cs`、`FishMMODeadlineScheduler.cs`、工程文件、链接编译的 M1 `DeadlineContract.cs` 与上游 `TimerWheel.cs`，逐文件 SHA-256 由 `run.py` 在构建前核对，`productSha` 为其清单哈希。
- 后端只有真实 FishMMO：`DeadlineProviderKind` 仅剩 `FishMMO = 1`，旧编号 0 与未知值在 `GetProviderId`、`Create` 均明确抛 `ArgumentOutOfRangeException`。没有重新编译 Reference，没有假替身或备用库。
- 历史证据（不编译、不代表现行活动后端）：旧双后端证据对应提交 `3b7c469f9c8b58eef13bf33094599277e0792dbd`，原样留在本目录 `evidence/`；已退役的 `ReferenceDeadlineScheduler.cs` 与 `evidence/` 6 个文件的哈希登记在 `binding.json` 的 `history`，`run.py` 只核对它们未被改动。新结果一律写到本目录之外的新目录。

## 固定外部真值与边界

1. 构造与参数边界：容量为 0、负数或超过可表示上界 `1073741824`、启动刻度为负、轮槽数越界、未知及旧编号 0 provider 均拒绝；负向时钟、空缓冲、非法 offset/length、非法 Owner、非未来到期、默认票据按 M1 合同拒绝；初始 `NowTick` 等于起点。
2. 同刻与积压：四个 Owner 预约同刻/相邻刻，重复 Owner 拒绝；`DrainDue(output, offset, count)` 的 `offset` 是目标缓冲偏移（不是跳过到期项），`moreDue` 表示剩余未取；未取完积压时 `AdvanceTo` 抛 `InvalidOperationException`；同刻重复推进无副作用。
3. 重排、取消与世代：同槽不同世代是独立 Owner；改签产生新票且旧票失效；旧票取消/改签、已消费票取消、已取消票取消均为 false；同身份取消后可重新预约。
4. 多轮与长跨度：初始刻度 1000、`int.MaxValue + 5000` 长跨度越过 32 位半程窗口，以及 `0xFFFFFF00` 起的 uint 环绕，逐项核对到期与顺序。
5. 停启与代际：Reset 推进 epoch，旧票全部失效且不能取消/改签重启后的新活票；Dispose 幂等，之后 `AdvanceTo`/`DrainDue`/`Reset` 抛 `ObjectDisposedException`，`TrySchedule`/`TryCancel`/`TryReschedule` 返回 false。
6. 容量只是初始提示（增长）：预言机不再有固定容量上限，合法预约只在非未来到期或同 Owner 已有有效预约时失败。构造容量 2 时第三票成功，增长前的原票可取消、改签并按原票据真实交付；增长后重复 Owner 仍拒绝、积压阻断规则不变（`growth`，24 条）。容量 1 时增长保持远端索引与到期序（`farGrowth`，17 条）；已有未取到期项时增长不破坏积压，随后 Reset 旧票失效（`readyGrowth`，26 条）。
7. 跨世界与错票：两个独立真实 Fish 世界，同数值 `(Slot, Generation)` 互不相通；一方的票据在另一方取消/改签必须拒绝且不影响其活票，`cross.worldAToB` 与 `cross.worldBToA` 双向各跑一遍（各 15 条）。
8. 随机混合：种子 884211（容量提示 8、轮槽 16）与 517913（容量提示 4、轮槽 4），各 100 步预约/取消/改签/推进/有界投递/重启，每步与独立预言机核对。种子、步骤和脚本与旧版相同；因预言机取消容量上限，原先因容量满而预期 `fail` 的预约现在预期成功（两种子合计 47 条期望随之变化，均为旧 `fail` → 新 `ok` 或票号顺延）。

## 负控映射（隔离场景，退出码 3，只有指定断言变红）

| 故障注入 | 指定失败断言 | 注入缺口 | 旧标签（提交 `3b7c469`） |
| --- | --- | --- | --- |
| ignore-cancel | `nc.ignore-cancel.3.staleCancel` | 取消恒返回 true | 同名同目标，注入点由 Reference 改为真实 Fish |
| accept-stale | `nc.accept-stale.3.acceptStale.stale` | 过期票被别名到活票取消 | 同名同目标，注入点改为真实 Fish |
| drop-partial-drain | `nc.drop-partial-drain.6.dropPartial.drain` | 部分投递截断为 0 | 同名同目标，注入点改为真实 Fish |
| reorder-due | `nc.reorder-due.5.reorder.order` | 同刻投递乱序 | 同名同目标，注入点改为真实 Fish |
| cross-world-leak | `nc.cross-world-leak.3.crossWorld.cancel` | 另一真实 Fish 世界的票据别名到本世界活票 | `cross-provider-leak` / `nc.cross-provider-leak.3.crossProvider.cancel`；原为 Reference→Fish，改为 Fish A→Fish B |
| ignore-reset-epoch | `nc.ignore-reset-epoch.5.ignoreReset.oldTicket` | Reset 旧票仍可取消新活票 | 同名同目标，注入点改为真实 Fish |
| duplicate-schedule | `nc.duplicate-schedule.2.schedule.A@9` | 同 Owner 重复预约被接受 | 同名同目标，注入点改为真实 Fish |

7 个负控的目标断言含义与步序全部保留，没有删除任何有效负控。

## 有效断言数变化

旧证据 722 条 → 现行 441 条，变化全部可逐类对上：

| 类别 | 旧 | 现行 | 说明 |
| --- | --- | --- | --- |
| Reference 臂脚本断言 | 318 | 0 | 双后端退役，差分臂取消 |
| 后端间轨迹一致性 | 18 | 0 | 六组脚本各 3 条，只剩一个真实后端，无对照对象 |
| 仅 Reference 的身份/构造断言 | 16 | 0 | `referenceId`、`getReference`、`refCapacityZero`、`refStartNegative`、`refType` 及 11 条 `ctor.*.ref` |
| Fish 臂脚本断言 | 318 | 318 | 按名称逐条保留，`expected` 仅随机混合中 47 条随预言机语义变化 |
| 跨世界 | 30 | 30 | 改为两个真实 Fish 世界，双向保留 |
| 身份/构造（Fish） | 22 | 26 | 新增旧编号 0 拒绝、容量负数、容量超上界 4 条 |
| 容量增长 | 0 | 67 | `growth`、`farGrowth`、`readyGrowth` |

`minChecks` 由 500 改为 441，等于现行正常档的精确断言数：少一条即失败，不是放宽门槛。

## 证据

新结果由 `run.py --world-root <隔离树根> --out <新目录>` 写出：`receipt.json`（编译闭包、套件 SHA、DLL SHA、各档退出码与红项）、`build.log`、`none.jsonl.gz` 与 7 个负控 JSONL。旧 `evidence/` 原样保留。未测 Unity、AOI 正式接线（A23）、性能与云端指标。
