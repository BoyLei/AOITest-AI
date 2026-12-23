# A11 / M06-P — 独立双真后端黑盒预言机

## 最短调用链与职责

`Independent.csproj` → `Program.Main`（独立 M1 脚本、数学期望预言机、可撤负控）→ `ProviderAdapter`（薄适配，包裹 `DeadlineProviders.Create` 返回的真实 `IAoiDeadlineScheduler`）→ 真实 `ReferenceDeadlineScheduler` 与 `FishMMODeadlineScheduler`（共享 M1 `DeadlineContract` 与上游 `TimerWheel`）→ JSONL 断言、退出码 0/3。

- `OracleWorld`：独立数学真值，只用符号票号、归属、到期时刻与受理序维护待办列表，按 `(DueTick, Sequence)` 排序推导投递与 `moreDue`；不读产品堆、轮或票据字段。
- `Runner`：同步驱动预言机与后端，把不透明 `DeadlineTicket` 登记为世界前缀符号票（如 `w:3`、`A:1`、`B:1`），逐项比较 M1 操作结果并累积两后端规范轨迹。
- `ProviderAdapter`：正常档完全转发；负控档仅在隔离场景注入一个明确缺口，证明本预言机能检出该类缺陷。负控不是产品变体，也未修改产品。

## 已验证基线来源

产品 6 文件与提交 `3b7c469f9c8b58eef13bf33094599277e0792dbd` 逐文件一致；M1 合同 `DeadlineContract.cs`、参考实现 `ReferenceDeadlineScheduler.cs` 与 FishMMO 上游 `TimerWheel.cs` 均真实存在并参与编译，不是假件。`DeadlineProviders.GetProviderId` 与常量核对上游提交 `1155a0dee2f99be82fb358628c88f1bb4c280577` 与 blob `a263d0aab5125448b72984ec1b4de9f0d4251091`。M1 旧验收不代替本卡接线，本卡只证明 M1 合同下两种真后端同义。

## 固定外部真值与边界

1. 构造与参数边界：容量/启动刻度/轮槽数越界、未知 provider、负向时钟、空缓冲、非法 offset/length、非法 Owner、非未来到期、默认票据均按 M1 合同拒绝；两后端初始 `NowTick` 与起点相等。
2. 同刻与积压：四个 Owner 预约同刻/相邻刻，重复票据拒绝；`DrainDue(output, offset, count)` 的 `offset` 是目标缓冲偏移（不是跳过到期项），`moreDue` 表示剩余未取；未取完积压时 `AdvanceTo` 拒绝 `InvalidOperationException`；同刻重复推进无副作用。
3. 重排、取消与世代：同槽不同世代是独立 Owner；改签产生新票且旧票失效；旧票取消/改签、已消费票取消、已取消票取消均为 false；同身份取消后可重新预约。
4. 多轮与长跨度：初始刻度 1000、`int.MaxValue + 5000` 长跨度越过 32 位半程窗口（远端索引→时间轮），以及 `0xFFFFFF00` 起的 uint 环绕，逐项核对到期与顺序。
5. 停启与代际：Reset 推进 epoch，旧票全部失效且不能取消/改签重启后的新活票；Dispose 幂等，之后 AdvanceTo/DrainDue/Reset 抛 `ObjectDisposedException`，TrySchedule/TryCancel/TryReschedule 返回 false（按产品已冻结 M1 合同）。
6. 跨世界与错票：Reference→FishMMO 与 FishMMO→Reference 双向混装，同数值 `(Slot, Generation)` 两世界独立；A 的票据在 B 上取消/改签必须拒绝且不影响 B 活票。
7. 随机混合：种子 884211（容量 8、轮槽 16）与 517913（容量 4、轮槽 4），各 100 步预约/取消/改签/推进/有界投递/重启，每步与独立预言机核对，并断言两后端逐项轨迹完全一致。

## 负控映射（隔离场景，退出码 3，指定断言变红）

| 故障注入 | 指定失败断言 | 注入缺口 |
| --- | --- | --- |
| ignore-cancel | `nc.ignore-cancel.3.staleCancel` | 取消恒返回 true |
| accept-stale | `nc.accept-stale.3.acceptStale.stale` | 过期票被别名到活票取消 |
| drop-partial-drain | `nc.drop-partial-drain.6.dropPartial.drain` | 部分投递截断为 0 |
| reorder-due | `nc.reorder-due.5.reorder.order` | 同刻投递乱序 |
| cross-provider-leak | `nc.cross-provider-leak.3.crossProvider.cancel` | 跨后端票据泄露到本世界 |
| ignore-reset-epoch | `nc.ignore-reset-epoch.5.ignoreReset.oldTicket` | Reset 旧票仍可取消新活票 |
| duplicate-schedule | `nc.duplicate-schedule.2.schedule.A@9` | 同 Owner 重复预约被接受 |

证据：`evidence/assertions.jsonl.gz`（正常档全部 722 条原始 JSONL）、`evidence/negative.json`、`evidence/receipt.json`、`evidence/source.sha256`、`evidence/style-gate.txt`、`binding.json`、`SUITE.sha256`、`run.py`。未测 Unity、AOI 正式接线（A23）、性能与云端指标。
