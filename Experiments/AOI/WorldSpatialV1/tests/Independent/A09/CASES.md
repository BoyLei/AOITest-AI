# A09 / M03+M05 前缘期限 — 独立精确有理数 oracle

目标：以不依赖产品算法的精确有理数外部真值，验证 `BoundaryPredictor.Predict` 对可信连续直线轨迹、完整实体形状前缘、旧登记覆盖和世界/区域期限输出临时扫掠盒 P 与最早保守复查时刻；不能证明时必须立即复查、不授予向前安全期。

## 最短调用链与真值构造

`BoundaryRequest(NowTick, TicksPerSecond, Position, Orientation, Shape, Plan, CellWidth, RegisteredCells, WorldLimitTicks, Regions, ExistingNextCheckTick)` → `BoundaryPredictor.Predict` → `BoundaryResult(Outcome, Failure, Sweep, NowTick, NextCheckTick, EffectiveHorizonTicks)`。

`ExactMath.cs` 的 `Rational` 把输入 `double` 按 IEEE-754 二进制值精确转为 `BigInteger` 分数；`ExactOracle.Solve` 从请求与手算形状包围盒独立枚举旧登记格相邻的全部网格线、求每个移动端点越过每条格线的精确有理数时刻，按闭区间规则取事件右极限格集合，得到最早失去覆盖的连续时刻 `tEdge`，再做保守 `floor(tEdge * TicksPerSecond)`，与 `min(WorldLimitTicks, Regions.StrictestTicks, Plan.ValidUntilTick - NowTick, ExistingNextCheckTick - NowTick)` 取最小。全程不调用产品的时间取整、事件步或格判定函数；扫掠盒按精确有理数区间扩展后与产品 double 值比对（相对容差 1e-9）。

## 用例计数与覆盖

49 条用例、584 条断言（每条正控 13 项：outcome/isProven/failure/nowTick/horizon/nextCheckTick/hasForwardSafety/sweep 六轴；每条负控 8 项含默认 Sweep 与零安全期）。
- 正控 31 条：零速与零分量、正/负向前缘、对角最早触边、边边相切（含角格登记与未登记）、格洞（立即/后续进入）、既有预约收紧、世界/区域/计划/触边四项取最小、多观察者更严格期限先于旧预约生效、非整数 tick 触边、1e-9 容差上下两侧、大 tick 跨度、球/胶囊/旋转盒手算包围范围。
- 负控 18 条：InstantaneousOnly（曲线路径端点内但中途出）、计划过期、期限为零、覆盖洞、空/空引用覆盖、非法输入（NaN、零频率、负期限、非单位四元数、非法形状/速度、既有预约过期）。

## 实测结果：原 694b6dc 反例与修复版 2e7d2fe 复验

**原提交 694b6dc（修复前）**：干净运行 `dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A09/Independent.csproj -c Release` → 退出码 3，49 用例 / 584 断言 / 6 失败，首错 `hole.entered.later.horizon`。其余 29 条正控与全部 18 条负控通过。6 条失败归因为同一个产品缺陷：`BoundaryPredictor.FloorTicks`（`BoundaryPredictor.cs:479-499`）在 `|value - rounded| <= 1e-9 * max(1, rounded)` 时把接近整数的连续触边 tick 向上取整，违反 design/17 §3「不晚于失效点」与 A00「floor nonnegative absolute subticks to a host tick」。未改预期迎合实现，最小反例原样保留于 `evidence/minimal-counterexample.json` 及 `evidence/counterexample-*.json`：

1. `subtick.near.integer.below`（最小反例，宽 1、前缘 0.5、速度 2000000000/1999999999 ≈ 1.0000000005 m/s、1000 tick/s）：精确 `tEdge*1000 = 499.99999975`，保守整 tick 应为 **499**；原 694b6dc 返回 **500**（`EffectiveHorizonTicks=500`）。tick 500 时前缘 `1.00000000025 > 1.0`，已进入未登记格 (1,0)。
2. `hole.entered.later`（宽 8、位置 7.2、盒宽 0.8、速度 5 m/s，double 输入 `7.2+0.4 = 7.6000000000000005`）：精确 `tEdge*1000 = 79.99999999999989`，保守整 tick 应为 **79**；原 694b6dc 返回 **80**。tick 80 时前缘 `8.0000000000000009 > 8.0`，已进入缺失格 (1,0)。

对照正控 `subtick.near.integer.above`（499 vs 500 对称侧）与 `subtick.outside.tolerance` 均通过，排除整类取整误判。

**修复版 2e7d2fe（非作者同版复验）**：`Prediction/Boundaries/` 12 个文件与提交 `2e7d2fe` 逐文件哈希一致，断言与预期/逻辑/配置未改；原套件实跑退出码 **0**，49 用例 / 584 断言 / 0 失败，`errors=0`、`firstError=""`。干净输出保存于 `evidence/clean.stdout.jsonl`（584 条断言全部 `ok=true`，末行 result 为 `cases=49,checks=584,errors=0,firstError=""`），空 stderr 保存于 `evidence/clean.stderr.txt`。两条近整数反例已通过：`subtick.near.integer.below.horizon/nextCheckTick` 期望与实际均为 **499** 且 `sweep.maxX=true`；`hole.entered.later.horizon/nextCheckTick` 期望与实际均为 **79** 且 `sweep.maxX=true`。版本绑定与哈希清单见 `evidence/receipt.json`（原反例 JSON 保留不作为现行通过依据）。

## 静态门禁

- 原 694b6dc 初次门禁：`change_gate.py check --project "$PWD" --baseline Jobs/Resume/hyf-A09.json --dotnet "$(which dotnet)" --checker .../GateBuild/bin/CSharpGate/release/CSharpGate.dll --language 14.0 --allow <产品12+独测明确清单>` → `Checked C# files: 10; violations: 26`，26 项全部位于产品位置记录参数 PascalCase 命名（`BoundaryRequest.cs` 11、`BoundaryResult.cs` 6、`RegionLimits.cs` 3、`SweepBounds.cs` 6）；独测 2 个 C# 文件 0 违规。
- 修复版 2e7d2fe 复验：同一检查器与 14.0、`hyf-A09.json` 基线、全产品与独测明确清单运行，`Checked C# files: 10; violations: 0`、`CHECKER_EXIT=0`、退出码 0；26 项命名红已消除。完整命令与输出见 `Jobs/Resume/A09-retest-report.md`。

## 非目标

不测真实格登记写入、时间轮/调度器、观察者通知、Unity 资源、并发与性能；曲线路径由 `MotionTrust.InstantaneousOnly` 负控表达不可证明，未构造未知加速度下的可证明安全期。
