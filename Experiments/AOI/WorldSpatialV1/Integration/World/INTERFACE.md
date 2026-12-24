# A21 整帧世界集成接口契约（Integration/World）

本文件记录 A21 真实整帧驱动、固定 campaign 输入、黑盒命令行入口与对前置模块交接边界的确认；实现位于同目录。

## 1. 真实装配边界

- 唯一正式世界入口为 A24 `PublicAoiWorld`/`IAoiWorld`（`Integration/PublicFacade`）。A21 不复制/替换 A23 宿主、A11 provider、A08/A07 桶、A09/A10/A12 安全期、A13/A14/A15/A18 观察者发布或 A16 精判；不维护影子真值。
- `WorldSpatial.A21.csproj` 只引用 A24 工程（A24 已通过源链接编译未修改 A23 三源，故不再引用 A23 工程，避免重复类型）、A19 Replay 工程与 A04 Static 工程；无第三方依赖。A21 仅通过 A24 公共 API 驱动世界，探针读取只使用公开只读入口。
- 静态场景输入使用 `IStaticSceneData` 固定夹具（`WorldFixtures`）：大立方体 9 格、半径 5 球 5 格（不含四角）、带洞 L 形 3 格、负坐标 2 格、跨场景同局部 ID 与第三场景卸载隔离；原形/顶点三角形/烘焙格均显式提供，不用 AABB 填洞。
- A19 依据其真实公开接口保留为固定线协议与回放来源；A21 运行器不复制假件。A19 R4/R5 不在本卡扩写：见第 6 节。

## 2. 公共驱动 API（`WorldSpatial.V1.Integration.World`）

- `WorldFrameDriver.Create(string campaignId, DeadlineProviderKind provider, WorldSession? owner = null)`：按固定 campaign 与真实 Reference/FishMMO provider 建立唯一 A24 宿主；`owner` 可显式覆盖以验证双世界同输入不共享状态。
- `WorldFrameDriver.World`：唯一真实 `PublicAoiWorld`，可做额外只读/公开接口探针。
- `WorldFrameDriver.Run()`：一次性按固定 tick 顺序执行全部帧；每帧顺序固定为 **先按脚本顺序受理该帧写与观察入口，再调用一次 `World.Tick(t)` 统一提交本批输入与到期，最后采集只读探针**。回调监听在写入前就位；批内预留柄与已发布身份分开，撤销/失败后不进入已发布映射，死亡/复生按完整世代归档。重复调用返回同一结果不重放。
- 只读摘要：`Frames`（`WorldFrameReadout` 数组）、`Callbacks`（外部回调完整独立副本）、`CampaignHash`、`FixtureHash`、`FramesHash`、`ManifestJson()`、`ToNdjson()`。
- `WorldCampaignCatalog`：`Ids`（geometry/motion/observer/joint）、`SchemaVersion`、`FixtureHash`、`CampaignHash(id)`、`Describe(id)`。
- 每帧 `WorldFrameReadout` 包含：显式 Tick 结果与前后发布版本；每条脚本操作的真实返回（`Status/Route/MembershipChanges/VersionAfter`）；所有已出现逻辑实体的已提交快照（真实坐标、姿态、形状、Pose/ShapeVersion、计划、A08 G 格集合、A07 路由、A12 预约、A10 证书、Fat/Tight 包围）；观察者独立区带、A15 归约交叉、Visible/Preload 批读；探针格发布桶成员；静态场景查询与身份视图；A16 精判覆盖/结论/缓存/建 B；独立回调净批副本；A08/A09/A10/A12/A16/A18/A20/A24 诊断计数；规范 JSON 摘要与帧哈希。
- 逻辑实体/观察者以固定键引用，输出不泄漏运行环境的句柄槽位/世代或绝对路径；`FramesHash` 为 `SHA256("i:tick:frameDigest\n")`。

## 3. 固定 campaign 与三席黑盒命令

三席在各自树写 `tests/Independent/A21/{Geometry,Motion,Observer}`，仅以本目录发布命令、campaign ID/版本、`CampaignHash`/`FixtureHash` 运行固定输入并对照自己的独立真值；不调用 A21 产品作期望、不改 A21 产品。创建后运行 `--list` 读取实际哈希。

- 列出全部 campaign 与哈希：
  `dotnet run --project Experiments/AOI/WorldSpatialV1/Integration/World/CampaignRunner/CampaignRunner.csproj -c Release -- --list`
- 输出共享清单（不执行帧）：
  `... -- --manifest`
- 运行固定 campaign 逐帧规范 NDJSON（首行清单、每帧一行、末行帧数与 `framesHash`）：
  `... -- --campaign <geometry|motion|observer|joint> --provider <Reference|FishMMO> [--owner <WorldId:SessionId>]`
- 仅取哈希摘要（JSON）：
  `... -- --campaign <id> --provider ... --hash`
- `CampaignRunner` 失败退出非零（参数 2、运行异常 1）；输出为确定性规范文本，可逐帧摘要复算与绑定同版同输入。

固定 campaign 内容（均由本目录 `WorldCampaignLibrary`/`WorldJointCampaign` 定义并纳入 `CampaignHash`；`WorldFixtures.CanonicalText()` 纳入 `FixtureHash`）：

- `geometry`：3 静态包（大立方体/球/L/负坐标/同局部 ID/额外场景）、动态多格/球/大盒/L/负坐标实体、A07 Fine/Coarse/Large 互斥路由与阈值边界、Large 覆盖西→东且 A07 返回 Unchanged 仍由装配层发布双静止观察者净变化、批内覆盖+观察者视域一次归约、同批往返零净、Abort/重放、中间实体移除与同槽重生旧柄隔离、静态包卸载、A16 层标签/完整覆盖/回退探针。
- `motion`：真实 A10/A12/A11 时间线：100ms 前缘触边（5m/s，前缘 0.5m 到格边）、50ms 计划余期上限（等价时刻计划余期 0 不授窗口）、200ms 世界预测上限、窗口内 PoseOnly 样本仅写姿态且 A/P/格检查 0、真实到期先重核再保守清旧计划、跨界按真实目标格重建 G、重签新票/旧票失效、批 Abort/重放、运动失效后保守样本、静止停放无票可靠唤醒、显式参考回退保留既有到期、320ms 再到期复核。
- `observer`：双独立观察者 V/U/预载与跳切 V↔U（一次版本三条净变化、另一观察者零回调）、暂存批合并视域与成员移动只归约批末净差、第三观察者观察静动态同格叠加、死亡/同号复生旧新世代不抵消、远跳切全清、移除观察者不影响世界版本与其他观察者、A16 覆盖层标签与回退、A20 回调借用寿命由公开诊断见证。
- `joint`：同一时间线联合：静态+动态+三观察者、实体与镜头同帧运动、Large 覆盖迁移与双相机净变化、转向/变形撤证、200ms 到期重签、到期后样本保守清零与 Abort 不泄漏、批提交、Large 死亡同号重生、静态卸载、Reference 回退与最终对账。

## 4. 作者自测与负控

- 命令：`dotnet run --project Experiments/AOI/WorldSpatialV1/Integration/World/SelfTest/SelfTest.csproj -c Release`（退出 0，输出 `A21 author self-test PASS checks=N`）。
- 覆盖：四 campaign × Reference/FishMMO 真实两 provider、双世界/双相机隔离与同输入确定性、A09/A10 保守 499/79 边界（真实 PublicAoiWorld 端到端：到期前仅写姿态、到期 tick 先重核、跨界发布与净变化）、回调异常隔离/借用寿命/回调内重入排队下一 Tick/回调内 AbortPending 丢弃排队写、E05 容量原子不足与无效观察者、A16 全内/全外/混合/IsComplete=false 与层标签、A07 Large、事务、旧代、静态卸载、回退。
- 测试侧可撤负控（仅测试视图注入症状，不改产品；用于证明断言敏感，不冒充产品变异测试）：
  `... -- --fault <miss-due|wrong-zone|fake-bucket|borrow-tamper|layer-label|callback-reentry-pollute>`
  每项命中指定断言时打印 `A21 NEGATIVE <fault> HIT FAIL neg.<fault>...` 并退出 1；撤除后（无参数全量自测）恢复绿。原始红/绿日志见 `evidence/`。
- 作者自测及三席独立测试按 T12 另开干净窗口复跑；性能测试继续暂停。
## 5. 交接边界确认与决定（A21 责任范围）

1. **A00 延迟发布与单版本 Tick（2026-12-24 用户定案）**：覆盖早期“同 Tick 多版本”解释。A21 每帧先受理脚本操作再一次 `Tick(frame.Tick)`；同批创建/写入/删除/观察者/覆盖/静态与到期合并为至多一个已发布版本（版本增量 0 或 1），首次 `Tick(0)` 合法，之后重复同刻不消费输入。`CommitPending` 仅检查并返回 `Unchanged`，`UpdateLayerCoverage` 受理返回当前路由的 `Unchanged` 决策、实际结果在 Tick 后读取；批内往返净状态不变时不推进版本。回调内写入排队到下一前进 Tick，回调内 `AbortPending` 仅撤销下一批，不触碰当前版本/借用。旧断言已按此迁移并记录语义原因。
2. **A24 `AbortPending` 回调内措辞修正**：A24 `INTERFACE.md` 曾写“清空回调内已受理的排队写”，而代码清空全部排队写。A21 确认实际行为与合同一致并在此更正措辞：**回调内 `AbortPending` 丢弃全部尚未应用的排队写与暂存创建（包括更早回调留下、尚未应用的写），不触碰已提交版本/时间/观察者，也不回拨回调前已暂存批**。证据：`AbortInsideCallback...`（回调内排队写随后被丢弃，下一 Tick 不应用/不发布，世界版本与其余状态保持）。
3. **A02 行存储共享槽表**：保持既有边界：A02 `DynamicRowStore` 未接入 A01/A24 权威句柄槽表；A21 不新增 A02 共享槽表、不改 A02；密集行尾换使用 A24/A01 同一存储。证据：geometry/observer/joint 诊断 `DenseRemapFailureCount==0`、observer 中间移除 `DenseTailSwapCount==1` 且业务 ID 反查与稳定 Handle 正确。
4. **A20 借用寿命/不读半批**：回调内 `ActiveCallbackLeaseCount>0`（实测 1），回调返回后为 0；异常订阅者不影响其余订阅者收到完整净批副本；容量不足 E05 返回 `InsufficientCapacity` 且目标缓冲零写入，恰满返回完整结果。证据：`RunCallbackIsolationAndReentry`、`RunAbortInsideCallbackAndCapacity`、`RunObserver`。
5. **A16 精判层标签与回退**：A24 统一以 `options.Layer` 标记覆盖格（本卡 campaign 均为 Coarse），Large 使用完整实际覆盖格而非代表格；全内/全外完整证明快路不建 B、混合/贴边/IsComplete=false 回退 `ExactGeometry`、缓存同版复用且姿态变化失效；精判不反写粗区带或 A07/A08 登记（`PrecisionBodyDirtyWriteCount==0`、观察者区带/版本前后不变）。证据：geometry/observer/joint 各帧 `precision` 与 `RunObserver`、`RunJoint`。
6. **A07 Large 交接**：静止双观察者对 Large 覆盖西→东即使 A07 返回 Unchanged/路由版本不变，装配层仍发布一次版本并各出一条净变化；同批覆盖+观察者视域变化按批初/批末求净仅一个 observer 通知；同批 West→East→West 零净；Abort 无泄漏；Fine↔Coarse↔Large 迁移、旧代/同号重生隔离。证据：`RunGeometry` f100/f200/f300/f340/f400/f450、`RunJoint` f0/f100/f280。
7. **A10/A12 同世界时基/更严期限/旧票/A03 暂存隔离**：真实 `PublicAoiWorld` 下同刻签发、499/79 保守边界、世界/计划/区域期限最小值、到期先重核不清旧窗口、新计划/新票替换与旧票不误投、Abort/重放/批提交不提前发布暂存状态；双 provider（Reference/FishMMO）均运行同一套件。证据：`RunMotion`、`RunJoint`、`RunConservativeBoundaries`、`RunConservativeBoundary79`。A03 的未提交冲突/窗口快照隔离仍以 A10 既有接口与 A24 公开入口纪律为准（本卡不直接写 A03 暂存区）。
8. **A14 回调异常隔离/重入**：首订阅者抛异常被记录（`CallbackFailures` 含观察者、版本、消息）并继续交付其余订阅者/后续批次；重入写返回 Queued 不修改当前已提交版本，下一前进 Tick 应用并发布；回调只读当前完整版本。证据：`RunCallbackIsolationAndReentry`。
9. **A23/A24 残余不可达发布失败/登记回滚**：公开入口当前无法稳定触发 A03/A08 已提交后成员发布失败；A21 未伪造触发，保留 A23/A24 已披露残余风险（失败返回默认句柄但不回滚已提交状态），调用方不得假定撤销。证据：所有 campaign `PublishFailures==0`、`ObserverSyncFailures==0`。
10. **A19 R4/R5 与 A11 长跨度远堆、A17**：A19 R4（独立侧 PreloadFootprint/未来 footprint 覆盖缺口）与 R5（构造期未来帧 ClassifyCell 纯度/等长头部假设）未在 A21 扩写；本卡 campaign 使用 A19 真实公开脚本接口且不使用非确定性 footprint，把这些列为 A21 未验证边界与后续测试席可扩展项。A11 长跨度远堆未在本卡超过 520 tick 的时间线中触发（与 A12/A11 长跨度风险交接一致，列为未验）；A17 表现边界不在 A24/A23 真实链中，本卡未越权扩写或模拟。

## 6. 不做与未验

- 不改 Contracts、A23/A24/A19/A02/A07/A08/A10/A11/A12/A13/A14/A15/A16/A18/A20、其他卡、tests/Independent、Vendor、全局设置；不改 A02 或新增 A23/A24 公共接口。无新公开契约承诺（除本卡集成驱动/运行器自己的 API）。
- 未验：三名非作者独立 Geometry/Motion/Observer 验收尚未执行；Unity Editor/PlayMode、A22 性能/分配、并发/多线程、真实网络与世界时间源重启未验；A24 公共入口未暴露静态 A16 精判（只暴露动态 `TryEvaluatePrecision`），因此静态 A16 精判属既有接线缺口，A21 仅以 A04 静态查询/身份/几何与动态 A16 覆盖验证，不伪造静态精判。
- 本卡真实整帧证据仅由作者自测与静态/变更门禁构成，不替代独立真值验收与唯一只读评审。
