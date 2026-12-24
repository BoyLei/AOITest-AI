# A22 Benchmarks/Cloud 本地基准工具链接口与边界

本目录是 A22 的本地可做部分：不联网、不开云、不上传、不部署、不调用旧 L1/004.2 数据；本地运行只作工具链冒烟，不宣布 P01 通过，也不构成性能结论。正式云 Linux 固定机 P01 仍需用户另行授权后执行。

## 1. 真实边界与已发现缺口

- 真实世界入口固定为 A24 `PublicAoiWorld`（`WorldSpatial.V1.Integration.PublicFacade`）；运行器不复制宿主、provider、桶、观察者或影子真值，只经公开 API 驱动，并读取公开只读诊断计数。Reference/FishMMO 均经真实 `DeadlineProviderKind` 与 public `ProviderId` 核对，记录实际开关与 provider 并拒绝静默回退。
- **R0 开关门（发布依赖）**：`BenchmarkPredictionOption` 通过反射绑定 `DeadlineHostOptions.PredictionEnabled`，并在构造世界后回读核对。若当前已发布宿主不具备该属性，R0 保持 `Blocked`（`P01-GAP-R0-PREDICTION-SWITCH`）：请求包含 R0 的会话在世界创建前被拒绝，不伪造计时/差值；R1/F1 沿用旧默认 On。A23 推送 `PredictionEnabled`（默认 true，false 为关预测）后，重编译本工具链即可自动真实设置 `PredictionEnabled=false` 运行 R0；此时 `BenchmarkR0EvidenceValidator` 与独立复算同时强制 Boundary/Issued/Certificate/预测预约/到期投递为 0、输入仍为 GuaranteedLinear、普通样本全部走实际 Recheck 而非 PoseOnly。未以 `InstantaneousOnly` 或改输入假关。
- 等待依赖（本轮未改已发布源码）：A23 `aoi-c2/a23-r0` 的 `PredictionEnabled` 推送与调度通知前，本树基线只能编译运行 R1/F1 与 R0 证据校验合成用例；待推送后再在最新 dev 上编译验证 R0 实接并跑正式全量三臂。

## 2. 固定夹具（fixture）

- `BenchmarkFixtureCatalog` 固定 48 个场景：移动 0/10/100% × 观察者 0/1/2/3（2 与 3 覆盖 2+）× 视域密度 Sparse/Dense × 到期 Simultaneous/Dispersed；`entityCount=17689`（133×133 格心，格宽 8m，位置 4.5+8k，安全余量 0.25m）、`deathBirth=64`（tick60 移除尾部 64 并创建 64 个新 ID）、固定种子 `20261224`、固定 11 帧 tick 0/20/40/60/80/100/120/140/160/180/200。
- 帧段：`First`（tick0 登观察者+创建全部初始实体）、`Command`（tick20 初始 SetMotion；tick60 采样+死亡/出生；tick100 采样+更新观察者+续签 SetMotion）、`Normal`（无到期普通采样/期末保守采样）、`Due`（分散到期非峰值）、`Peak`（同时到期 tick80/tick180）。
- 形状包含单位盒、半径 0.75m 球、每 4096 个索引一个 40m×40m 多格巨物；速度约 0.04–0.05m/s，200ms 内不触边，预期到期 tick 由夹具独立模拟（不调用产品函数）得到，并在运行时与 `ProcessedDueCount` 增量逐帧核对。A09/A10 更长期限/更严外部期限等高风险边界仍由 A21/A10 既有独立验收与后续云端固定输入覆盖。
- 哈希绑定：`fixtureHash = SHA256("A22-Fixture-v1\n" + spec.CanonicalText() + "\n" + hostProfile.CanonicalText())`；`scriptSha256` 对实际生成脚本（帧/操作/位置/形状/计划）规范文本做 SHA-256；`sourceTreeSha256` 对 `Experiments/AOI/WorldSpatialV1` 下相对排序的 `.cs/.csproj/NuGet.Config`（排除 bin/obj/evidence/tests）逐文件哈希合并。固定 `BenchmarkHostProfile`：格宽8、余量0.25、Coarse、1000 ticks/s、预测上限200、容量=entityCount+deathBirth+16、区域200/300/500、Fish 256槽、A07阈值64/16/2。
- 本地冒烟可用 `--local-smoke --entities N` 使用同生成器缩减实体数；fixtureHash 改变且 `localSmoke=true, p01Eligible=false`，不得与正式 17,689 夹具结果混用。

## 3. 三臂、串行交错与原始记录

- 臂目录：R0（预测关+Reference，Blocked）；R1（预测开+Reference，Available，期望 providerId=`reference-deadline-m1`）；F1（预测开+FishMMO，Available，期望 providerId=`fishmmo-timerwheel-1155a0dee2f9`）。
- 顺序：预热轮按请求顺序运行全部臂且不计入统计；测量轮按固定种子/轮次轮换正反序：`start=(round/2)%n` 前向旋转，奇数轮反转；实际运行清单写入 `session.json` 的 `runs`（预热 + 每轮每臂一条）。
- 每个非空运行目录写入 `receipt.json`、`trace.jsonl`、`run.log`。A00 延迟发布迁移：每帧先按脚本受理输入（预留身份/观察者句柄同批可写），随后一次 `world.Tick(plan.Tick)` 统一提交输入与到期，再执行公开只读探针；独立预期按批末最终状态重算，不把 Tick 前半成品当真值。`trace.jsonl` 每帧记录：
  - 计时 `durationTicks` 与当前线程分配 `allocatedBytes`（`Stopwatch.GetTimestamp`、`GC.GetAllocatedBytesForCurrentThread`）；计时区覆盖公开写/观察受理、一次 `world.Tick` 与公开只读访问，排除快照/摘要/日志/复算/oracle/文件写入。本阶段仅源码调整/编译与静态检查，不运行基准。仅测量当前线程分配；GC 收集采样与跨线程分配未验证。
  - 输入与实际写：各操作种类计数、`actualWrites`、`operationRejectCount`、操作返回状态摘要；公开访问：GetVisible/GetPreload/GetState/ReadPublishedCell 调用与写入数；回调批/变化数与无序校验和；`expectedDue/processedDueDelta/rejectedDueDelta`；公开诊断增量：PoseOnly、IssuedCertificates、BoundaryPrediction、A08 Recheck/Rebuild/Expansion/Truncation、RegistrationScalar、BodyBuild、Precision*、LayerCoverage、LargeObserverDiff、SubscriptionCellReads、DenseTailSwap、PublishFailures/ObserverSyncFailures。
  - 独立输入真值与语义摘要：逐实体公开快照与脚本最近写入位置/形状/存在性核对计数；观察者区带/Visible/Preload 批读排序摘要；`frameDigest` 仅含用户可观察语义与到期/操作状态，不含 provider、耗时或绝对路径。
- R1 与 F1 逐帧同义核对：要求同夹具/脚本/源哈希、同为预测开、不同真实 provider、各帧 tick/segment/expectedDue/processedDueDelta/operationStatusDigest/entityDigest/observerDigest/frameDigest/coverageDigest 相等；否则标记不可比及首个差异，不做单因归因。R0 路径额外记录 `inputSetMotionGuaranteedLinear`、`certificatePresentCount`、`appointmentPresentCount`、`coverageDigest`、`expectedDue=0`（Off 无预测到期），R0/R1 的注册覆盖与可观察语义差异由复算器 `r0r1` 段单独披露；只称策略工作范围净差，不称等义加速。

## 4. 独立复算器（Recompute）

- 独立工程 `Recompute/Recompute.csproj` 不引用产品程序集，仅读原始 `session.json` 与各运行 `receipt.json/trace.jsonl/run.log`。
- 校验：JSON 结构、任务/场景/夹具/脚本/源树绑定、真实 provider/开关/退出码/首差异、trace 与 receipt 哈希、framesHash、逐帧到期一致、语义 mismatch 计数为 0、绝对路径脱敏、实际运行清单与轮换顺序一致。
- 固定公式（`A22-Recompute-v1`）：样本为每帧 `durationTicks*1000/frequency` 毫秒；均值为 `sum(x)/n`；P95/P99 为升序最近秩 `ceil(p*n)-1`；方差为总体方差 `sum((x-mean)^2)/n`；标准差为其平方根；同时报告升序原始分布、分配均/总/最大与原始计数合计。按臂/分段池化统计，并按配对轮次计算三组差值：
  - `R1-R0`、`F1-R1`、`F1-R0`；每组每指标先在各轮算 `metric(armA,round)-metric(armB,round)`，再报告配对轮数、均值/最小/最大差与逐轮明细；指标含 meanMs/P95Ms/P99Ms/maxMs/meanAllocatedBytes。
  - 任一侧缺测（例如 R0 Blocked）标 `available=false` 并保留原因 `missing arm ... (R0 blocked: P01-GAP-R0-PREDICTION-SWITCH)`，不伪零。
- 输出 `recomputed.json`、`recomputed.txt`、`recomputed.sha256`；哈希绑定 session/receipt/trace 与输入合并哈希。复算支持 R0/R1/F1 三臂差值（R1−R0、F1−R1、F1−R0），对 R0 强制证据规则（Off 不预测、全部普通样本实际重核、GuaranteedLinear 未降级），并输出 `r0r1` 覆盖/语义差异帧与不可比披露。自测用合成已知样本与真实小会话原始 trace 独立对照公式/排序/分位/差值/排序清单/可比性/脱敏/R0 门。

## 5. 本地命令

在仓库根执行：

```sh
dotnet build Experiments/AOI/WorldSpatialV1/Benchmarks/Cloud/SelfTest/SelfTest.csproj -c Release
dotnet Experiments/AOI/WorldSpatialV1/Benchmarks/Cloud/SelfTest/bin/Release/net10.0/SelfTest.dll
dotnet Experiments/AOI/WorldSpatialV1/Benchmarks/Cloud/SelfTest/bin/Release/net10.0/SelfTest.dll --fault <wrong-provider|absolute-path|missing-due|wrong-order|noncomparable|bad-percentile|r0-fake-off-predicts|r0-only-flag|r0-instantaneous-only|r0-off-no-recheck|on-default-changed>
dotnet Experiments/AOI/WorldSpatialV1/Benchmarks/Cloud/BenchmarkRunner/bin/Release/net10.0/BenchmarkRunner.dll --list
dotnet Experiments/AOI/WorldSpatialV1/Benchmarks/Cloud/BenchmarkRunner/bin/Release/net10.0/BenchmarkRunner.dll --arms
dotnet Experiments/AOI/WorldSpatialV1/Benchmarks/Cloud/BenchmarkRunner/bin/Release/net10.0/BenchmarkRunner.dll --session --scenario p01-move100-obs2-dense-dispersed --arms R1,F1 --rounds 2 --warmup 1 --local-smoke --entities 256 --death-birth 16 --out <本地目录> --source-root Experiments/AOI/WorldSpatialV1
dotnet Experiments/AOI/WorldSpatialV1/Benchmarks/Cloud/Recompute/bin/Release/net10.0/Recompute.dll --session <本地目录>
```

云端正式三臂（需 R0 开关发布且用户授权后）：`BenchmarkRunner --session --scenario <场景> --arms R0,R1,F1 --rounds 3 --warmup 1 --out <云机会话目录> --source-root Experiments/AOI/WorldSpatialV1`，随后对同一目录运行 `Recompute --session`。


## 5.1 全量 P01 编排与可校验续跑（方案 A 准备）

- 固定清单 `BenchmarkFullP01.Plan`：48 个 `BenchmarkFixtureCatalog` 场景固定顺序，三臂 R0/R1/F1，各 1 预热 + 3 正式轮，每场景 12 次、总 576 次；固定种子 20261224。`manifestHash` 对固定清单规范文本（`A22-P01-Manifest-v1`，含每场景 fixtureHash/顺序/配置）做 SHA-256；`plan-manifest.json` 绑定完整清单。
- CLI：`BenchmarkRunner --orchestrate --plan --out <目录> [--source-root <路径>]` 只读预检，逐场景输出 `skip/run/rerun/blocked` 与原因，不创建/修改任何文件；`BenchmarkRunner --orchestrate --run --out <目录> ...` 串行执行并支持断点续跑。若任一请求臂 Blocked 且存在待运行场景，run 在创建任何世界/写入前以 exit3 拒绝。
- 每个场景独立目录 `<out>/<scenarioId>/`：`session.json`、每运行 `receipt.json/trace.jsonl/run.log`、`recomputed.json/txt/sha256`、`environment-samples.jsonl` 与 `scenario-manifest.json`。场景 manifest 绑定 plan/manifestHash、源树哈希、fixture/script、预期/实际运行 ID 与 provider ID/顺序、全部证据文件哈希、环境采样哈希与计时分离。根目录 `progress.json` 原子写入（temp+move）记录固定场景状态、完成列表、当前/下一场景、开始/结束/耗时、实际运行清单（每场景+全局扁平）、环境采样引用与校验结果；`orchestration-audit.jsonl` 追加审计事件。
- 续跑强校验：重新读取 evidence 并核对 plan/source/fixture/script/arms/rounds/seed/manifest 哈希、session 运行顺序、每 receipt 绑定与真实 provider、文件哈希、环境采样哈希、fresh independent `RecomputeEngine.Recompute` 与存储 `recomputed.json/txt/sha256` 完全一致、计时字段与进度记录一致；仅完整且全部通过才 `skip` 且不重写证据。缺文件/半场景/哈希或版本不符/损坏复算/场景 manifest 篡改→不跳过：隔离移动到 `<out>/quarantine/<scenario>-<时间戳>[-n]` 并审计后重跑；全局 progress 篡改/配置不符/源树不匹配→fail-closed `Invalid` exit4，不执行不覆盖。progress 缺失但场景证据完整时可校验后采纳，不重跑。
- 环境与开销分离：`BenchmarkEnvironmentSampler` 在场景前/后与每次运行前/后记录 loadavg、活跃进程数/前三个进程工作集名、可观测 `pmset -g therm`（不杀进程、不抢占），运行中后台低开销轮询 loadavg；采样自身毫秒开销单列。场景 manifest `timings` 分离 `fixturePreparationSeconds`、`buildFirstFrameMs`（First 建场帧）、`measurementWarmupMs`/`measurementFormalMs`（非首帧测量）、`traceAlgorithmMs`（trace 帧时长合计，保持原测量口径）、`sessionWallSeconds`、`verificationSeconds`（复算/哈希/manifest/校验）、`environmentSamplingOverheadMs`、`totalScenarioWallSeconds` 与 `orchestrationOutsideTraceSeconds`；验证/日志/采样不进入帧计时，首帧仍留在 trace 且另列，不宣称稳定加速。
- 负控增加 `orch-skip-no-validate`、`orch-tamper-still-skip`、`orch-repeat-completed`、`orch-verification-in-timing`，与既有 R0/负控合计 15 项；逐条 ASSERT 输出，负控均以指定 `FAIL neg.*` exit1 并撤除后全绿。

## 6. 未验证与不做

- 未执行云 Linux 固定机、不上传、不部署、不开云付费实例；本地数字只是小夹具冒烟，不是 P01 结论。
- 未实现/未验证：R0 真实关预测、云端串行交错多轮正式证据、真实云端 GC/跨线程分配、Unity Editor/PlayMode、无已批准预算不设毫秒放行线、旧 L1/004.2 数据替换、大范围 48 场景云上时长。
- 不修改已发布源码、Contracts、A21/A23/A24、其他卡、保留测试隔离目录或全局设置；不改默认行为，不替代 A21 功能独立验收。
