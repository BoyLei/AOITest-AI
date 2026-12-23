# A19 实现与对外说明

新增目录 `Experiments/AOI/WorldSpatialV1/TestHarness/Replay/`，不修改任何既有源码、公共契约、Unity 工程或其他卡目录。

1. `WorldSpatial.A19.csproj`：net10.0 类库，显式编译列表，TreatWarningsAsErrors/Deterministic，引用 `../../Contracts/WorldSpatial.Contracts.csproj`。
2. `ReplayIdentity.cs`：`ReplayIdentity` 静态身份域检查。世界/会话均为正数，实体/观察者槽位非负、世代为正；检查完整所有者匹配与完整生命期相等（同槽不同世代不是同一实体）。
3. `ReplayEvents.cs`：`ReplayFrameKind`（First/Normal/ConcentratedRenewal/SameTickExpiry）、`ReplayEventKind`（Motion/Teleport/Death/Spawn/ObserverUpdate）、`ReplayCell`、初始实体/观察者种子与不可变 `ReplayEvent`。
4. `ReplayDigest.cs`：固定字节序 SHA-256 摘要写入器；不依赖平台格式化与文化。不直接对 `ViewSpec` 仅哈希 footprint 是否为空。
5. `ReplayValidation.cs`：数值/矩形/视域/体型域校验。体型支持 Box（三轴尺寸正）、Sphere（半径正）、Capsule（半径正且高度至少包容两端球）；预载必须包含可见。
6. `ReplayGeometry.cs`：几何占用粗格与观察者粗带分类；盒用闭区间格范围，圆用圆与闭合格矩形距离平方判定，支持 IViewFootprint。
7. `ReplayScript.cs`：不可变输入流 `ReplayScript`（Seed/Owner/TicksPerSecond/CellSize/FrameCount/Digest/InitialEntities/InitialObservers/Events/EventsAt/FrameKind/FrameDigest）。`ReplayScriptBuilder` 提供 AddEntity/AddObserver/AddMotion/AddTeleport/AddDeath/AddSpawn/AddObserverUpdate/MarkConcentratedRenewal/MarkSameTickExpiry/Build。Build 演练生命期与计划到期并拒绝重复句柄、重复存活业务标识、旧句柄复用、死体写入、未知实体/观察者、越界时刻和非正种子。`ReplayScript` 当初始观察者或观察者更新事件含非空 footprint 时，按帧累计截至该帧的实际占用粗格并排序去重，缓存帧级探针时间线：`FrameDigest(tick)` 只使用该时间线第 tick 项；整脚本 `Digest` 与事件摘要使用最终帧的全回放探针。`ReplayDigestEncoding.AddView` 对每个非空 footprint 依次写入存在标记、Version、探针格数量及每格坐标和 `ClassifyCell` 分类（使用与真值相同的闭合格矩形）。
8. `ReplayScenario.cs`：`M01Fixed`、`TeleportFixed`、`RespawnFixed` 与 `Generated(seed[,owner])`。Generated 固定 1000 tick/s、8m 格、240 帧、5 初始实体、2 个独立观察者，含第 80 帧三实体集中续签、第 160 帧四实体真实同刻到期、死亡重生、观察者更新与到期后继续输入；内部 SplitMix64 使用完整 64 位种子。
9. `ReplayTruth.cs`：`TruthFrame`/`TruthEntityFrame`/`TruthObserverFrame` 与 `ReplayTruth`。从流以分段闭式公式计算实际坐标（不逐帧累积误差），每帧重算占用格、每观察者粗带和相对前一帧的净变化；提供 PositionAt/ZoneAt/FrameDigest。`FrameDigest(tick)` 绑定 `script.FrameDigest(tick)`、该帧实际坐标/粗格/净变化、当前观察者视域及截至该帧的 footprint 探针（`AddViewDigestForTick`），不读取未来帧或整脚本全局摘要。不含任何产品 AOI 引用。
10. `FineClipOracle.cs`：独立形状-可见矩形真实 XZ 相交判定；球/胶囊为圆投影，盒为闭矩形相交；不读写粗区带。
11. `ContinuityOracle.cs`：检查相邻帧位移不超过实体最大速度/时基的跳变审计；显式 Teleport 和 Spawn 时刻豁免；返回首个违例字符串或 null。
12. `SelfTest/SelfTest.csproj`、`SelfTest/NuGet.Config`、`SelfTest/Program.cs`：作者正反自测控制台，无第三方测试框架，通过退出 0、失败打印首个 FAIL 并退出 1。含非空 VisibleFootprint/PreloadFootprint/ObserverUpdate footprint 的摘要内容绑定、差异判别与无关格不影响摘要的自测；新增 FP05–FP09 帧局部回归：未来瞬移新增占用格、未来首次引入 footprint、未来更新、更新与瞬移组合时 tick0..3 的帧输入与真值摘要不变、tick4 分叉敏感，整脚本绑定保留，无 footprint 脚本摘要兼容与前缀不泄漏。

异常语义：数值越界/非法身份/不支持体型/非法视域为 ArgumentOutOfRangeException（ArgumentException 子类）；重复身份与语义冲突为 ArgumentException；标注与实际集中续签/到期数量不符为 InvalidOperationException。全部在创建或 Build 时拒绝，不静默修正输入。

未实现/未验证：未接入 IAoiWorld 或真实运动/调度后端，未证明产品预测、时间轮、桶或表现层语义，未做 Unity/性能测试。
