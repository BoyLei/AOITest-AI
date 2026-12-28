# A15 独立观察执行席｜手算真值与脱敏证据

产品：`Experiments/AOI/WorldSpatialV1/Observers/Reducer/`（提交 `362ec7df5bbefc902eb982f7623feb91bd663cc6`，12 文件与 DSF 修复版逐字节一致，SHA256 见 `PRODUCT.sha256`）。实际执行者：DSF。测试：`Independent.csproj`、`Program.cs`、`NuGet.Config`（net10.0 控制台，无外部依赖）。

## 调用链与真值来源

`Apply(ZoneHitDelta)` / `Establish(observer, entity, ReadOnlySpan<CellHit>)` → `PublishBatch()` → `ZoneBatchResult(States, Changes)`；`TryGetState` 读局部计数（无记录=Hidden），`ClearObserver` 清单观察者。真值由本目录手算固定流与 `Oracle` 独立集合模型交叉核对，不引用产品归约逻辑；`Oracle` 仅用 `Dictionary<CellKey, ZoneHitKind>` 与批初/批末区带比较。

## 固定流与手算预期

| 场景 | 输入与手算真值 | 断言数 |
| --- | --- | ---: |
| O01 固定流 | 甲 V={1,2},U={3}；乙 V={4},U={2}。批初 Boss G={1,2}：甲 vis=2 Visible、乙 pre=1 Preload，0 通知。G→{2,3}：甲 vis=1,pre=1 仍 Visible（Boss 失去一格仍可见），乙仍 Preload，0 通知。G→{3,4}：甲仅 Visible→Preload，乙仅 Preload→Visible。再以观察者/批内 delta 反序重放，逐观察者结果相同。 | 58 |
| T12 多格表 | 甲 V={1,2,4},U={3}；vis=2,pre=1 Visible → 离开可见格1 (1,1) Visible 无通知 → 同批可见格2换4 (1,1) Visible 无假退出 → 格4 V→U (0,2) Visible→Preload 一次 → 缓冲全失效 (0,0) Preload→Hidden 一次且记录清理。 | 39 |
| RT 同帧往返 | 同帧 Hidden→Visible→Hidden→Preload→Hidden 零通知；同批多次往返终态 Visible 时恰好一条 Hidden→Visible；已有可见命中时增删预加载格保持 Visible（Visible 优先）；重复/缺失删除幂等不减穿。 | 38 |
| DIV 双观察者与 V/U 互换 | 同实体同格 C1：甲 Visible、乙 Preload，两通知相异；同格互换类别后甲 Visible→Preload、乙 Preload→Visible；ClearObserver(甲) 不影响乙，乙未触及不再通知。 | 45 |
| GEN 世代/跨层/负控 | 同槽新代 gen6 有 3 可见+1 缓冲命中，旧代 gen5 删除不抵消新代；Fine 与 Coarse 同 X/Z 算两格，负坐标格有效；错会话/错世界/负槽/零代返回 InvalidHandle；非法层/类别/自相矛盾 Establish 返回 InvalidInput；重复删除返回 Unchanged；计数始终非负。 | 34 |
| RB 重建回退 | Establish 按本观察者已发布局部格重建计数且不通知，不影响另一观察者；空基线清记录后重新进入从 Hidden 发一次 Visible。 | 34 |
| DIFF 差分固定流 | 23 步固定流（5 个提交批），产品与独立参考模型逐状态、逐变化、逐计数交叉核对；批末 Hidden 记录清理；批内状态/变化唯一性与排序不变量。 | 97 |
| 构造与基线 | 构造归属与非法 WorldSession 拒绝。 | 13 |

合计 380 条断言，0 失败。

## 实际命令与结果（脱敏）

- `dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A15/Independent.csproj -c Release` → 退出码 0，`{"checks":380,"failures":0,"result":"PASS"}`；完整逐条断言在 `run.log`。
- `change_gate.py check --project "$PWD" --baseline .../hyf-A15.json --dotnet ... --checker .../CSharpGate.dll --language 14.0 --allow <19 个新增文件，排除 bin/obj>` → 退出码 0，`Checked C# files: 10; violations: 0`，`CHECKER_EXIT=0 FILES=10`。原 fix 前 12 处 G-03 naming 违规已由 DSF 修复版消除；独测源码、断言与门禁未改。
- 原工程 `Assets` 既有格式违规未改、仅保留前轮披露，不称全工程 `Tools/CSharpStyleGate` 通过。

## 未验项

本卡仅覆盖 A15 归约器模块行为；未做真实世界/A13/A14/A18/A23/A24 集成、Unity 内运行、热路径 GC/性能、A00 公共 API 端到端。
