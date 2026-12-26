# A22 Benchmarks/Cloud 本地基准工具链接口与边界

**现行基准为 Fish-only 双臂，主线尚待统一验收。** 本文按 Mac A22 提交 `9c945e6fe9387c9ad8d8800c8f6f478d3017aa91` 说明工具行为。固定 FishMMO 时间轮后，只比较开启和关闭预测的端到端工作量与耗时净差 `F1-F0`。该差值包含预测、预约、到期处理和空间重核等工作的变化，不能据此推断更换后端的收益或时间轮自身的耗时。

[已审 C2 计划](../../../../../Docs/WorldSpatialV1/plan/C2.md)及其评审、历史报告和 [原始证据](evidence/) 保留当时的实验设计与结果。旧臂、旧会话和 L1/004.2 数据均不纳入现行配对、复算或续跑。

## 1. 双臂与真实时间轮

| [臂目录](BenchmarkArm.cs#L72-L98) | 预测策略 | `PredictionEnabled` | 实际后端 | 本夹具中的预测到期 |
| --- | --- | --- | --- | --- |
| F0 | 关闭预测 | `false` | FishMMO | 每帧为 0，普通位置样本逐个重核 |
| F1 | 开启预测 | `true` | FishMMO | 按存活实体的有效预约逐帧核对 |

[运行器](BenchmarkWorldRunner.cs#L120-L133) 通过 `BenchmarkHostProfile.CreateOptions` 设置 [A23 预测开关](../../Integration/Deadline/DeadlineHostTypes.cs#L29)（默认开启），用 `BenchmarkPredictionOption.Read` 回读后再构造 A24 `PublicAoiWorld`。每次运行都经 `DeadlineAoiHost → EntityDueBook → DeadlineProviders.Create` 装配独立的 [FishMMO 时间轮](../../Deadline/Providers/DeadlineProviders.cs#L92-L120)。世界会话内后端固定，无运行时回退。

两臂的 [回执](BenchmarkRecords.cs#L272-L282) 都须记录 `predictionOptionAvailable=true`，`appliedPredictionEnabled` 与该臂的 `predictionEnabled` 一致。`requestedProvider` 和 `actualProviderKind` 均为 `FishMMO`，`actualProviderId` 为 `fishmmo-timerwheel-1155a0dee2f9`。后端不符或中途切换即失败。

当前源码已提供开关。若臂目录检测不到可写开关，则将 F0 标为 `Blocked`（`P01-GAP-F0-PREDICTION-SWITCH`）。含阻塞臂的会话只写阻塞记录，不启动世界或生成差值。不能用降低运动可信度、删减输入或只改标签模拟关预测。

## 2. 固定夹具（fixture）

- `BenchmarkFixtureCatalog` 固定 48 个场景：移动 0/10/100% × 观察者 0/1/2/3（2 与 3 覆盖 2+）× 视域密度 Sparse/Dense × 到期 Simultaneous/Dispersed；`entityCount=17689`（133×133 排列，格宽 8m，位置 4.5+8k，安全余量 0.25m）、`deathBirth=64`（tick60 移除尾部 64 并创建 64 个新 ID）、固定种子 `20261224`、固定 11 帧 tick 0/20/40/60/80/100/120/140/160/180/200。
- 帧段：`First`（tick0 登观察者+创建全部初始实体）、`Command`（tick20 初始 SetMotion；tick60 采样+死亡/出生；tick100 采样+更新观察者+续签 SetMotion）、`Normal`（无到期普通采样/期末保守采样）、`Due`（分散到期非峰值）、`Peak`（同时到期 tick80/tick180）。
- 形状包含单位盒、半径 0.75 米的球，以及每 4096 个索引一个的 40×40 米多格物体。更长预测期限和更严外部期限等边界仍按 A09/A10、A21 的独立验收范围核对。
- [夹具](BenchmarkFixture.cs#L542-L646) 在实体到期所在的采样区间跳过该实体的普通位置写入，避免先撤销到期票。tick 100 保留位置与续签输入。两臂使用相同操作，所有 `SetMotion` 均为 `GuaranteedLinear`。独立模拟先处理同批移除与换计划，再统计仍有效的到期预约。
- **分段相同，到期数按臂核对。** 两臂沿用相同的[夹具分段](BenchmarkWorldRunner.cs#L76-L82)。例如，夹具在 tick 80 有同时到期的实体时，F0、F1 都标为 `Peak`，但 F0 的 `expectedDue` 恒为零，F1 使用夹具模拟值。每臂每帧均要求 `processedDueDelta == expectedDue`，零移动场景两臂均无预测到期。
- 夹具哈希为 `fixtureHash = SHA256("A22-Fixture-v1\n" + spec.CanonicalText() + "\n" + BenchmarkHostProfile.CanonicalText(spec))`。`scriptSha256` 对实际生成脚本（帧/操作/位置/形状/计划）规范文本做 SHA-256。`sourceTreeSha256` 对 `Experiments/AOI/WorldSpatialV1` 下相对排序的 `.cs/.csproj/NuGet.Config`（排除 bin/obj/evidence/tests）逐文件哈希合并。`BenchmarkHostProfile` 固定格宽8、余量0.25、Coarse、1000 ticks/s、预测上限200、容量=entityCount+deathBirth+16、区域200/300/500、Fish 256槽、A07阈值64/16/2。
- 本地冒烟可用 `--local-smoke --entities N` 使用同生成器缩减实体数；fixtureHash 改变且 `localSmoke=true, p01Eligible=false`，不得与正式 17,689 夹具结果混用。

## 3. 串行交错与原始记录

[会话运行器](BenchmarkSessionRunner.cs#L87-L189) 按请求顺序预热，预热只校验、不计入统计。[测量顺序](BenchmarkValidation.cs#L19-L41) 从第 0 轮起按 `(round / 2) % n` 旋转（整数除法，`n` 为臂数），奇数轮再反转。固定全量计划的预热顺序为 F0 → F1，三轮测量依次为 F0 → F1、F1 → F0、F1 → F0。`session.json`（`A22-Session-v2`）的 `runs` 保存实际清单，`pairs` 按轮记录 F0 与 F1。

每个运行目录保存 `receipt.json`（`A22-Receipt-v2`）、`trace.jsonl` 和 `run.log`。每帧先受理脚本输入，再调用一次 [`world.Tick(plan.Tick)`](../../Integration/PublicFacade/PublicAoiWorld.cs#L548-L570)，最后读取公开结果。宿主在[同一批次](../../Integration/PublicFacade/PublicFacadeBatch.cs#L173-L231)内推进时间、应用输入、处理有效到期项并发布。时间轮只负责交付到期项，[宿主按当前实际姿态重核](../../Integration/PublicFacade/PublicFacadeBatch.cs#L636-L694)，再决定续签或取消。

- **计时与分配**　[计时区](BenchmarkWorldRunner.cs#L177-L339) 覆盖输入受理、一次 Tick 和公开读取。`durationTicks` 来自 `Stopwatch.GetTimestamp`，`allocatedBytes` 来自 `GC.GetAllocatedBytesForCurrentThread`。批末快照与脚本真值核对、实体和观察者摘要、日志、文件写入与复算都在计时外。
- **工作量**　[逐帧记录](BenchmarkWorldRunner.cs#L341-L389) 包括输入、实际写入和拒绝数，GetVisible、GetPreload、GetState、ReadPublishedCell 等公开访问，回调批次、变化数与校验和，`expectedDue`、`processedDueDelta`、`rejectedDueDelta` 及空间重核、重建、精判、发布和观察者同步等诊断增量。
- **[F0 证据](BenchmarkValidation.cs#L230-L295)**　边界预测、签发、现存证书、预测预约、PoseOnly 和已处理到期均为零。`recheckSamplesDelta == inputSetPosition`，且实际 `recheckCountDelta >= inputSetPosition`。
- **[F1 证据](BenchmarkWorldRunner.cs#L420-L444)**　有 `SetMotion` 输入的帧要求边界预测增量、签发增量、现存证书数和预约数均大于零。两臂均须满足 `inputSetMotionGuaranteedLinear == inputSetMotion`、`actualWrites == inputOperations`，并核对提交结果和到期计数。

## 4. 独立复算器（Recompute）

- 独立工程 `Recompute/Recompute.csproj` 不引用产品程序集，仅读原始 `session.json` 与各运行 `receipt.json/trace.jsonl/run.log`。
- [Recompute](Recompute/RecomputeEngine.cs#L184-L281) 只接受状态为 `CompletedLocal` 的会话，核对版本、运行顺序、开关、后端、退出码、首个差异、帧哈希、逐帧输入、到期与回执合计、真值偏差和路径脱敏。旧版会话、退役臂、阻塞或失败会话均拒绝复算。输出 `recomputed.json`、`recomputed.txt`、`recomputed.sha256`，保留会话、回执、轨迹及合并输入哈希。

1. **确认能否配对。** `f0f1Comparable=true` 表示同源、同夹具、同脚本、同一真实后端且开关方向正确。逐帧对齐帧号、tick 和分段，[复算](Recompute/RecomputeEngine.cs#L744-L780)还核对输入总数及 `SetMotion`、`SetPosition` 数量。配对失败时不能给出有效双臂差值。
2. **分别看覆盖与可观察结果。** [`f0f1` 段](Recompute/RecomputeEngine.cs#L818-L878) 用 `coverageDigest` 比较注册覆盖，用操作状态、实体、观察者摘要及回调变化数和校验和比较语义。`coverageMatches` 与 `semanticMatches` 分别给出比对结果，`coverageDiffFrames` 与 `semanticDiffFrames` 列出差异帧。`frameDigest` 还包含到期和覆盖信息，跨臂不要求相等。配对成功不保证语义相同，有差异时须披露，不能声称等义加速。
3. **按分段计算 `F1-F0`。** [`A22-Recompute-v2`](Recompute/RecomputeStatistics.cs#L42-L49) 以 `durationTicks*1000/stopwatchFrequency` 换算毫秒。每臂分段报告升序样本、均值、最近秩 P95/P99（升序下标 `ceil(p*n)-1`）、最大值、总体方差和标准差，另列分配均值、总量、最大值及工作量计数合计。

每段按轮用开启预测的指标减去关闭预测的指标，负值表示开启预测时该指标较低。复算器只输出[这一组差值](Recompute/RecomputeEngine.cs#L1023-L1034)，对 `meanMs`、`p95Ms`、`p99Ms`、`maxMs` 和 `meanAllocatedBytes` 分别列出配对轮数、逐轮差值及均值、最小值和最大值。单臂诊断会话缺少配对，差值指标为 `available=false`，均值和极值为 `null`，不能补零。

## 5. 本地命令

以下仅说明 [CLI](BenchmarkRunner/Program.cs#L397-L409) 用法，假定在仓库根目录且已有对应 Release 产物。示例中的冒烟输出与全量目录应分开，均不得指向历史证据。

```sh
root=Experiments/AOI/WorldSpatialV1
cloud="$root/Benchmarks/Cloud"
runner="$cloud/BenchmarkRunner/bin/Release/net10.0/BenchmarkRunner.dll"
dotnet "$runner" --list
dotnet "$runner" --arms
dotnet "$runner" --orchestrate --plan --out A22-plan --source-root "$root"
```

`--list` 和 `--arms` 可单独查询目录。`--manifest`、`--session`、`--orchestrate` 三种模式互斥。只有 `--session` 可指定 `--arms`、`--rounds`、`--warmup`、`--seed`。默认双臂为 `F0,F1`，单场景默认 1 轮预热、2 轮测量。以下示例沿用上面的变量，缩减夹具并独立复算，`localSmoke=true`、`p01Eligible=false`。

```sh
dotnet "$runner" --session --scenario p01-move100-obs2-dense-dispersed \
  --arms F0,F1 --rounds 2 --warmup 1 --local-smoke --entities 256 --death-birth 16 \
  --out A22-smoke --source-root "$root"
dotnet "$cloud/Recompute/bin/Release/net10.0/Recompute.dll" --session A22-smoke
```

[作者自测](SelfTest/Program.cs#L67-L101) 可用 `dotnet "$cloud/SelfTest/bin/Release/net10.0/SelfTest.dll" --fault f0-only-flag` 单独注入负控。现行名称见 [FaultChecks.cs](SelfTest/FaultChecks.cs)，包括 `f0-fake-off-predicts`、`f0-only-flag`、`f0-instantaneous-only`、`f0-off-no-recheck`、`legacy-session-schema` 和 `legacy-arm-label`。历史负控记录不代表当前版本已通过。

## 5.1 全量 P01 编排与可校验续跑

[固定计划 `BenchmarkFullP01.Plan`](BenchmarkOrchestrationPlan.cs#L382-L413) `A22-P01-full-v2` 按目录顺序执行 48 个场景。每场景两臂各 1 轮预热、3 轮测量，共 8 次。全量为 **384 次**（96 次预热、288 次测量）。`plan-manifest.json`（`A22-P01-Manifest-v2`）绑定清单、顺序、配置和夹具哈希。

环境标识参与清单哈希。计划和运行须在进程启动前使用相同设置，不同环境使用独立证据目录。仅在 Windows 上精确设置 `A22_ENVIRONMENT_CLASS=windows-native` 才标为 `windows-native`，未设置或值不匹配时仍为 `other`。仅在 Linux 上精确设置 `A22_ENVIRONMENT_CLASS=cloud-linux` 才标为 `cloud-linux`，否则 Linux 标为 `linux`。macOS 沿用 `local-mac-not-cloud`，其他系统标为 `other`。

- CLI：`BenchmarkRunner --orchestrate --plan --out <目录> [--source-root <路径>]` 只读预检，逐场景输出 `skip/run/rerun/blocked` 与原因，不创建/修改任何文件；`BenchmarkRunner --orchestrate --run --out <目录> ...` 串行执行并支持断点续跑。若任一请求臂 Blocked 且存在待运行场景，run 在创建任何世界/写入前以 exit3 拒绝。
- 每个场景独立目录 `<out>/<scenarioId>/`：`session.json`、每运行 `receipt.json/trace.jsonl/run.log`、`recomputed.json/txt/sha256`、`environment-samples.jsonl` 与 `scenario-manifest.json`。场景 manifest 绑定 plan/manifestHash、源树哈希、fixture/script、预期/实际运行 ID 与 provider ID/顺序、全部证据文件哈希、环境采样哈希与计时分离。根目录 `progress.json` 原子写入（temp+move）记录固定场景状态、完成列表、当前/下一场景、开始/结束/耗时、实际运行清单（每场景+全局扁平）、环境采样引用与校验结果；`orchestration-audit.jsonl` 追加审计事件。
- [续跑校验](BenchmarkOrchestrator.cs#L355-L584) 重新核对计划、源树、夹具、脚本、双臂顺序、回执中的开关和实际后端、文件及环境采样哈希、计时与进度，并独立复算比对已存的三份输出。证据完整且一致才跳过。缺失进度时可采纳校验通过的场景。执行模式将不完整或损坏的场景目录移入 `quarantine/` 后重跑。[全局清单或进度配置不匹配](BenchmarkOrchestrator.cs#L1386-L1430) 时返回 `Invalid`（退出码 4），不覆盖原目录。
- 环境与开销分离：`BenchmarkEnvironmentSampler` 在场景前/后与每次运行前/后记录 loadavg、活跃进程数/前三个进程工作集名、macOS 上可观测的 `pmset -g therm`（不杀进程、不抢占），运行中后台低开销轮询 loadavg；采样自身毫秒开销单列。场景 manifest `timings` 分离 `fixturePreparationSeconds`、`buildFirstFrameMs`（First 建场帧）、`measurementWarmupMs`/`measurementFormalMs`（非首帧测量）、`traceAlgorithmMs`（trace 帧时长合计，保持原测量口径）、`sessionWallSeconds`、`verificationSeconds`（复算/哈希/manifest/校验）、`environmentSamplingOverheadMs`、`totalScenarioWallSeconds` 与 `orchestrationOutsideTraceSeconds`；验证/日志/采样不进入帧计时，首帧仍留在 trace 且另列，不宣称稳定加速。

## 6. 验收状态

Mac 分支上的工具链变更仍待主线统一验收。[单场景 `p01Eligible`](BenchmarkSessionRunner.cs#L51-L62) 要求双臂、非冒烟、默认种子和 17,689 个实体。该标记、`CompletedLocal` 或复算成功都不能单独证明 P01 通过。正式云端 Linux 固定机测量须在 A21 功能验收通过并另获授权后进行。运行器不负责联网、开云、上传或部署。本文不提供性能结论。Unity Editor/PlayMode、GC 收集、跨线程分配及云端全量时长均未在本次文档同步中验证。未经批准不设毫秒放行线，不更改默认行为。
