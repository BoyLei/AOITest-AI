# A18 独立几何执行席｜手算真值与脱敏证据

产品：`Experiments/AOI/WorldSpatialV1/Publication/`（提交 `c500b6b1613a7c3362e9f79de453ed7d3d936fea`，磁盘逐文件一致，SHA256 见 `PRODUCT.sha256`）。测试：`Independent.csproj`、`Program.cs`、`NuGet.Config`（net10.0 控制台，无外部依赖）。

## 调用链与真值来源

`Stage(CellDelta)` 仅入 `pending/touched` → `Commit()`：`ApplyPending()` 只写 `working` → `BuildNetChanges()` 比较 `committed` 与 `working` 得净差（无净差则 `Unchanged` 且不升版）→ 交换 `committed↔working` 并 `PublishedVersion++`、写 journal → `SyncWorking(changes)` 同步下一工作副本（失败则已发布版仍可读，后续 `Conflict`）→ `Dispatch()` 逐观察者发 `PublicationNotice`，期间 `publishing=true` 拒绝重入 `Commit`。读侧 `ReadCell/Contains` 只访问 `committed`；`ConsumeObserver` 按每观察者独立游标消费 journal，`RebuildObserver` 只推进本人游标。

真值用 `SnapshotModel`（仅在预期提交成功时按手算集合更新）与 `FaultStore`（写钩子注入查询、异常）独立核对；不照抄作者自测，不调用产品内部函数充当真值。

## 场景、故障注入与断言计数

| 场景 | 注入与手算预期 | 断言数 |
| --- | --- | ---: |
| ISO 删增间读隔离 59 | 基线 v1 提交后在 `working.Add(c1,e1)` 前注入外部 `ReadCell/Contains`：此时版本仍为 1，旧格 `c0` 完整可读、`c1/c4/c6` 不可见；提交一次后四层多格（Static/Fine/Coarse/Large）同时在 v2 可见，重复读一致，两观察者消费同一组 4 条净差。 | 59 |
| RB 工作副本失败回滚 46 | `working.Add(c1,e1)` 一次性抛异常 → 原异常重抛、版本仍 1、已提交快照全格不变；清故障后重试同批得 v2 与 3 条净差；`AbortPending` 后 `Commit` 为 `Unchanged`、版本不变、无泄漏；随后新提交 v3。 | 46 |
| PS 交换后重放失败 25 | `PublishedVersion==2` 后的 `SyncWorking` 阶段注入 `Add` 异常 → `InvalidOperationException` 含原 inner，但已发布版不回拨（v2 新快照完整可读、重复读一致），后续 `Stage/Commit` 为 `Conflict`；v1 观察者仍可消费 v2 净差。 | 25 |
| CB 回调异常与重入 45 | 回调内读到完整 v2，`Commit()` 返回 `Reentrant`，回调登记写入留待下一事务；`AbortPending` 清掉整批待写入（含同批先前观察者登记的 c3 与 c9），仅余 c4 在 v3 发布；B 抛异常不阻断 A 通知，首个异常重抛；通知与 journal 游标相互独立。 | 45 |
| NOOP 无净差 22 | 同批删/加同格、加/删空格、重复加、缺失删、空批全部 `Unchanged`，版本不变、不通知、不写日志；真实变化才升版并通知一次。 | 22 |
| CUR 游标断版与局部重建 34 | `journalCapacity=2`，B 逐批消费到 v3、A 停在 v0 → A 返回 `Gap` 且游标不前进；A `RebuildObserver` 后游标=v3、`UpToDate`，B 游标不受影响；v4 两条净差时 B 容量不足返回 `InsufficientCapacity`（Required=2/Written=0/目标缓冲未改写/游标不动），A 与 B 后续各消费 v4；`UnregisterObserver` 后本人 `InvalidObserver`、他人游标完好。 | 34 |
| NEG 构造与输入负控 27 | 非法 owner、空存储、同源双存储、非正容量、负初版、错世界/负槽/零代句柄、非法层、重复注册、未注册观察者、读容量不足目标未改写。 | 27 |

合计 258 条断言，0 失败。

## 实际命令与结果（脱敏）

- `dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A18/Independent.csproj -c Release` → 退出码 0，`{"checks":258,"failures":0,"result":"PASS"}`；逐条断言见 `run.log`。
- 首错记录：首次实跑 `ISO.mid.version: expected=1 actual=2`，原因是夹具把故障钩子挂在每次提交后互换角色的单一存储上；又发现回调第二次通知时版本变为 3、读容量负控目标格仅 1 个成员。修正夹具（钩子挂双存储并以 `PublishedVersion` 限定阶段、回调按版本分支、读容量负控用 2 成员格）后 0 失败，未改动产品。
- `change_gate.py check ... --language 14.0`（及 `latest` 复核）结果见独立测试回执 `hyf-A18-report.md`（派工任务报告，不在本提交内）。

## 未验项

仅覆盖 A18 发布边界模块行为；未做真实世界/A13/A14/A15/A23/A24 集成、Unity 内运行、多线程竞争与热路径 GC/性能。A00 合同所述「回调内 AbortPending 仅影响后续写入」与产品当前「清理整批 pending（含同分派中先前观察者登记的写入）」的语义差异已在本测试中如实记录，是否需对齐由提交人/设计方判定。
