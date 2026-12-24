<!-- Remote handoff reference: sanitized copy of the independently approved original technical plan; original SHA256 58961d4003a9bab70dc1204694da64075326a2487398fd51f7133063c26f2ecc. Original local evidence directory names and private links have been generalized. This is not a new approval or a byte-identical original. Latest Fish-only Growth V2 supersedes retired Reference paths in T04/T06 V3. -->

# 静态独立身份 / 观察者查询 / 双流净通知 V3（最小依赖修订，待同版双审）
作者独立技术评审，2026-12-24。需求方 已确认静态独立身份与接口、动态柄不变、业务统一消费三区。冻结 V1 358e508767761cf6e298c569a777eaf8daaee9c18d7ad56909bdfafd523e5cc0，双审 FAIL 原件独立评审一 8d18f0df7761d7f469bec06cb14f6b1d9951b1fbc1592602fb4b8975d96dd3d4、独立评审二 4fe098b14b4bbbc3ad7e3d77a411400d9b1b192a6500826c729b5a21d7a901ea 均回读，保留历史。V2 是独立后续计划；不属于 T04/T06 当前修复，不改产品/公开源码、不跑任何测试或性能、不提交推送。当前 DSF-A22 的原产品基线 4d8c66caf6a8b7e5484232595901ebe82012966f；协调人已合独立测试卡，开工前必须冻结届时真实 HEAD/source/suite。任何已确认 T04/T06 方案通过不是静态新增事务域通过。

## 0. V2 → V3 定稿最小修订
冻结 V2 SHA256 a9196795f24df5fc4604e02c6654a309bc13d20b95fa59edc6abf5e43c326037；两席及协调人确认仅四处编译/依赖阻断。V3 不增加任何卡、功能、API、写权限或测试范围；保留 V2 所有约束和历史回执，与 V2 不一致处仅以本节及相应行的最小修订为准。
1. StaticMembershipDelta 唯一定义/编译在 Static/StaticMembershipDelta.cs，由 A04 SP 项目负责；SRP 仅向下引用 SP 与 Contracts，SP 不引用 SRP，无复制类型/双编译/循环。M01 的真实 A04 生产输出交 SR 消费。
2. C02 typed 公共合同明确是首次统一静态事务接线 T01、真实双流派发 T07、最终公开 Z01 的直接前置，不靠间接猜测。
3. G02 只读/受理负例可先准备；完整独立绿必须等待 T04Gate，绑定真实 context 后用实际 Tick 验新 StaticKey 已提交；未完成正例不结案、不解锁 G03。
4. T14 新静态域晚失败直接依赖 E08 真宿主精判入口（非仅叶缓存 E07），冻结 A24 真实 cache 前后及回滚；E08 依 T01、不依 T14，因此无环。Q01 等其余 54 卡原表逐行相同（含 C02 作为被依赖卡本身不动）。

## 1. 两席问题闭合
|阻断|V2修订|
|---|---|
|B1 网格元数据/原点/层|§2 锁零原点、世界现有 CellWidth、独立 Static 层，真实 adapter 验证 manifest 与 legacy 明示保证。不猜宽，不增原 IStaticSceneData 字段，不支持非零 origin 或独立静态宽度。ST-G01..06。|
|B2 身份/接口粒度|ST-C01/02 分合同值比较与实际 live key；ST-M01..05 真实A04源；ST-Q01..04 四个独立读取、Q05 同版安装；待全合格才公开完整 IAoiStaticQueries，不暂用 no-op event。Q01–Q04先验真实内部读桥/真实 A04-贡献-结果叶模块（未接整体安装前不声称公开已提交读面已通过）；T01合一提交后Q05验真实世界版本；T子卡通过受信集成测试入口读取真实内部状态、真实内部事件（不写测试假的世界），Z01 将同一实现公开，A02/A03后才以真实公开双流接外部，Z02/Z03才是最终对外完整验收。|
|B3 实际格和访问成本|ST-G04/05/V01..03/R01..04/L01；真实S、(observer,cell,key,band) 旧新差一次归约，Large 扫描与真占格分记，禁止全场扫描变异。|
|B4 新事务与回调|§3 新静态索引读、订阅、贡献表、结果、缓存及批消息进入 T04 唯一有效提交域，静态晚写失败同版全撤；ST-T01..14、Z01。双流共版不先动后静；读相互可见。|
|B5 typed A16/A17|ST-E01..08 独立 StaticKey 与真实冻结原形及静态宽度覆盖，不会造动态柄。ST-A01..06 独立 per-stream 水位、首份同版快照握手、旧代/异常不自动重放、实际 sink。|
|B6 卡/运行/回退要求|§5 拆唯一行为、路径与依赖，独立 runner 和 P-/N- ID，真实入口/exit/证据/回退，旧 v1、原动态语义与用户选择保留。|

## 2. 冻结合同（待两席审，不是当前代码）
### 2.1 世界静态格与旧包
- 只支持世界 XZ 零原点，轴与坐标单位沿现有 A00。静态格宽 w = 现有世界 DeadlineHostOptions.CellWidth，构造后固定，正有限，8m/16m 是两个不同世界的配置案例；不新增独立静态宽/原点 Core 输入，不承诺任意偏移或跨世界搬同一 baked cell 坐标。静态格类型 BakedCell(X,Z)/内部层 IndexLayer.Static，与 Fine/Coarse/Large 同数值键不互转。真实闭包覆盖规则：点归 floor(x/w)，负次正规值仍数学负格；闭几何两端都 floor 包含（+8 恰落格1，-8 落格-1）。格盒 [i*w,(i+1)*w] 用于保守视域分类。静态实体原形顶点均是世界坐标，不能对局部网格再加原点或场景偏移。
- 原 IStaticSceneData 无宽/原点/烘焙版字段，保持不变；不能宣称 raw IAoiWorld.ImportStatic 自动拒错元数据。新增一个可移植纯C#宿主适配器（不改 IAoiWorld）：StaticHostContext.Create(owner,provider,hostOptions) 真实构造 PublicAoiWorld；context 保存同一个实际传入并冻结的 CellWidth、Owner、网格规范，并由该 context 唯一绑定 CheckedStaticSceneImporter。context 不提供接受任意 IAoiWorld/另传宽度的公有构造器，避免“配置验证正确却调用另一世界”。不反向让 A24 依赖 adapter。建议 manifest 值 StaticBakeManifest(FormatVersion, CellWidth, OriginX, OriginZ, AxisConvention, OriginalGeometryConvention)，v1 格式号=1，XZ、米、零原点、OriginalGeometryConvention 明示“原始世界网格或无网格则实际解析原语”、width 与宿主实际构造 CellWidth 精确同值，无隐式四舍五入。宿主从同一个冻结 options 构建世界及 adapter；不提供 world/context 可重新配对的 API，adapter 直接使用绑定实例，另传宽度或替换世界不可表示。manifest 比较绑定 context 的固定设置。只有格式正确、网格一致、包不空引用，才实际调用原 ImportStatic；返回原受理结果，非法 manifest 返回 InvalidInput，检查和外部只读数据异常不会污染任何待提交操作（签名/结果细节见卡）。Legacy 无元数据必须调用不同的 ImportLegacyTrusted(package, LegacyBakeGuarantee)，宿主以同一个世界配置显式证明该包按 w、零原点、XZ、版本1烘焙、原形约定，比较相同信息后才转原入口；无保证或不符拒绝；不从实际格推断。旧调用者如果继续直接使用 raw ImportStatic，合同仍是外部保证同域，不声称已验证未知数据。新增可选宿主适配接口不替换既有动态 Core 签名；若未来要 Core 强制元数据或支持非零 origin/静动独立 w，另经 需求方 批准设计。测试 8m、16m 两世界及跨宽、格式、非零 origin、轴错、Legacy 无保证、0/负坐标，真实调用计数和 pending 前后相等。
- IStaticSceneData 原有语义：无网格只有 BroadGeometry 本身就是实际解析原形才可作精判；不是把广义外接盒当真物体。Legacy 宿主明确保证该条件。A04 可接受零尺寸点/线/面（SceneLoader.ValidShape），A05.ShapeGeometry 同样允许零维。E02 验实际解析形体及退化几何，已导入但不能形成合法原几何（极端有限坐标算边界溢出等）返回精判不可用 false/default、保持粗区，不伪造成 Outside；独立精判记录可诊断，不能在业务首次显示才因已合法退化点抛异常。兼容适配器可在受理前拒绝不符合真原形合同的包，但 raw 已合法静态仍可粗查，不借本卡缩紧所有旧输入。

### 2.2 身份及外部读取
保留唯一 StaticKey(Owner:WorldSession,SceneId,LocalId,SceneEpoch) 全限定名 WorldSpatial.V1.StaticIndex.StaticKey；计划将原唯一定义移入 Contracts/Public/StaticKey.cs，去掉 StaticObjectView.cs 定义、A04 原依赖 Contracts 保持；无第二个值类型、hash和不等同。既有所有持有该类型的源码消费者重新编译验证；若先前确有发布 DLL 必须保持二进制可用，须另审 type forwarding，当前研究版不承诺旧 ABI 同时有效。0/负 scene/local 合法（按 A04），owner/session/epoch 正；default 无效。合同 Consumer 只验类型/值，不虚构活体；真实 A04 查找 current key 才验证存活。旧 epoch 卸载后永久不准用于新包。
候选 IAoiStaticQueries 保持 V1 五成员：TryFindStatic(sceneId,localId,out StaticKey)、GetStaticState(observer,key)、GetStaticVisible(observer,Span<StaticKey>)、GetStaticPreload(...)、event StaticZoneBatch StaticChanged；StaticZoneChange(StaticKey, old Zone,new Zone)。原 IAoiWorld/动态柄/动态 Changed 不改。Scope：同一 PublicAoiWorld 保有 ImportStatic/UnloadStatic、ObserverHandle 及唯一 Tick；新接口实现只在 ST-Z01 后一起公开，查询子卡先验真实内部读路，不提供暂时空事件的 facade。批读沿 ReadCount：Complete 双数正确、空0/0；不足 Required、Written=0、sentinel 原样；无效 observer 0/0 InvalidObserver；Version 只返回公共 PublishedVersion，不是 StaticIndex.Version。单查有效对象未关注=Hidden；world/session/旧key/无效 observer=NotFound。TryFind 只读当前已提交 key，失败 default。旧动态不能返回静态柄。

## 3. 真状态域与单次发布
每 observer 对静态真实占格 S，与静态关注 V / 独立 U 的交数 v>0 则 Visible，否则 u>0 Preload，否则 Hidden；exact 层不改粗态。候选稀疏存完整 (observer,StaticKey) 与两计数、结果集。真实输入结构 StaticMemberDelta(StaticKey,BakedCell,Added) 与 observer V/U 格差。新包/卸载用 A04 冻结真实 S 提取、保存卸载前键和实际 S；Large 不写遍全世界，Query 批量返回去重候选再求与局部格的真实 S 交。两个变化源的同一旧新贡献四元组 (observer,cell,key,band) 只计一次；选择受影响 (observer,key) 集合逐候选按最终 S∩V/U 算 exact counts（可优化同格贡献但须保真），不以候选 count 代格贡献、不每帧遍历全场。逆订阅只查变化格；无任何静态输入/关注格变化的普通动态采样不碰静态状态。视域版本变化可重算 footprint，即便最终关注格相同也不访问未变桶；带几何精裁剪的视图缓存应因 view revision 失效。现有 A04 Large 查询要遍历 Large 候选，必须单列实际扫描数，不说零。
**事务门禁**：T04/T06 最后整体 X08（或后续同语义最终 gate）双真实 provider 通过、实际 source/suite SHA 被静态方案记录、A24同源宿主统一事务成立后，方能接 S/T/Q/E 的正式世界路径。此前只允许按批准小卡做叶子功能；不在静态方案内重写现有 T04 plan 或向其授予 Reference 范围。新增静态域必须入同一事务：已提交 A04 manifest/key/epoch/buckets/Large/StaticVersion、冻结视域与静态格反向订阅、稀疏贡献/结果、静态 pending batch、静态几何/精判缓存及水位、所有公开诊断，均纳入旧值日志或待安装纯工作差。准备阶段计算双流末态、版本、所有 capacity/check；Apply/Install 禁止外部代码。只有整笔动/静/观察者/调度/install 均可无失败落地，才暴露一个 PublishedVersion。不得先公开动态版本或先 dispatch 一个流，再补静态。失败注入点必须确证静态成员、反订阅、结果/cache/通知已实际准备或写后、动态及真实轮也已动：恢复旧 manifest/key/epoch、两流查询、旧 StaticVersion/PublishedVersion、原时间和物理票、通知0；同目标新批可重新受理。已向调用者公开过的身份代次不能复活；隐私烧号在净零不可变可见身份。场景 manifest 真变但远处无 observer 仍推进世界版本＋1；同批净取消不推进，若还有别的合法变化允许按整批推进。
**事件合同**：同一有效 Tick 各 observer 各流至多一非空批；每流保存只相关旧/新区带净值，排序不承诺、两流谁先均允许；动态回调查静态和静态回调查动态都返回同一已发布末态及版号。新 observer 首订静默基线（既有动态不改）；有效 observer 首次从快照初始化，移除或同批注册再取消仅由宿主释放本观察者，不向消失 observer 新发事件。静态新 epoch 入相关格为 NotFound→Visible/Preload，旧相关 epoch 卸载→NotFound；未持有资源的 Hidden/NotFound 互转不产全场事件，Visible/Preload/Hidden 的真实变化净化后发，不补虚构中间态。失败不通知；控制守卫覆盖新增 StaticChanged event add/remove，外部 getter/footprint/IPrecisionView 运行中不能改订阅或世界。正式回调中写进下一个 Tick，Abort 只撤下一批，nested Tick Reentrant；单订阅者异常隔离不回滚。两个流作为同一 dispatch scope，Dispose 在两流全部派发后下一次非回调入口释放，不因两个逻辑分派间隙提前释放；借用 span 到当前订阅调用结束，跨期必须复制。不得因一个流为空阻塞另一个流。

## 4. 真 A16 与双水位 A17
A16 当前 LocalPrecisionEvaluator.EvaluateStatic(ObserverHandle,EntityHandle,...) 为旧专项测试入口，不能用于新产品静态键；保留历史测试兼容，但真实新 StaticPrecisionEvaluator 仅接 StaticKey 且静态 cache (observer, key)，不调用动态分代表或 BodyGeometry。可共享原始纯格证明/几何内核（不复制算法），独立静态宽 w 与 Static 层。A04 当前 TryGetStatic 的已提交原形 -> 一次冻结 StaticGeometry，同一 key 的稳定对象复用；拒旧 key、无效 observer、非局部候选。完整性证明必须保守涵盖真实原形；首版可用闭 AABB 全部格均已存在于真实 S 的**充分条件**，只验证实际 S、不补洞/不改登记；有缺格/洞/Large无法证明或超安全工作量，IsComplete=false 回到精确原形。完整格全内/全外且证明满足真实高度约束才快路（高度有界通常 Boundary）。L孔/Y偏置、球、零维、视图改变但粗格未变皆独测；不根据 world.PublishedVersion 无关增加清静态缓存，用 immutable key/shape引用/grid proof版本/完整观察者/视图版本及实际覆盖内容；卸载已提交/new epoch、observer注销/代次清局部键，Abort/未提交卸载不清。新增 cache 读账纳入 T04 外部执行 guard：准备期读结果可返回 true 但回退此次临时计数；异常/递归不污染，正常顶层读才计数。
A17 现 ZonePresentationBoundary.lastVersions 是仅 observer 的单流版本水位，不能直接同时喂动静流。新增 typed StaticZonePresentationBoundary、StaticZoneTransition、IStaticZoneTransitionConsumer，复用原纯消费协议或共享纯内核，不改现动态方法签名；每个 observer 的两路水位独立(完整 ObserverHandle,streamKind)，等价于两个独立实例。两个流同一版先后任意都处理；每流重复/旧版忽略，另流无消息不被当作等待任务。不把不同世界/场景/epoch或静动态业务同ID当同资源键。
初始化由**外部组合适配**执行，不是 Core 创资源：先为 observer 安装两流 handler、登记 initializing；首个成功 Tick 返回后（单线程非回调且没有再次 Tick），四个列表 GetVisible/GetPreload/GetStaticVisible/GetStaticPreload 全部 Complete 且 Version 全相同并等 PublishedVersion；发现不足先保持旧消费状态，重备缓冲重读全部四项；任一版本分裂或 observer 无效则拒完成，以后由宿主重新请求，不把半快照设置水位。四份一致后一次安装自己的表现镜像（仅标记资源动作的外部 consumer），两流各自 baseline=该版；初始化窗口如收到回调值则复制按完整键/stream/version 暂存，baseline以下（含等版）丢掉，高于者按每路版本净交付；不得用一方水位压另一方。普通不重新扫全世界。A17 消费异常保持既有协议：整批先验证、记本流水位后逐值交付，部分失败不回滚已提交世界、同版重放不补发；失败由外部标记 NeedsReconcile，明确停止声称此 observer 表现已完整；本轮不自动加载/重试，若要恢复，由业务明确发起同版四列表对账后重定基线（候选支撑，不接管资源）。observer注销/会话结束，清两流水位和外部 consumer 状态；不影响其他 observer；保全旧代事件不能作用于新代。精判和表现必须实际从真实 A04/A16/A17 路径取得证据，不允许测试自己实现临时静态状态冒充产品。

## 5. 唯一小卡及共通执行门槛
以下 ID 全加 ST-，不与计划作者 T04 S00–S10 重名。合同=本 V3 冻结 SHA+V2冻结继承+V1方向+A00+届时产品/source/suite；先通过本计划双审及用户明确实施授权。每卡依赖均须冻结通过，不能因准备了一个叶而启用未闭合的公开产品。所有文件名下未写明"拟新建"的为既有；拟命令、工程、架构和文件当前均未创建。
- P=本 static-v2 证据目录下 ProductWork 独立工作树；I=同目录 IndependentWork，冻结实际 HEAD 与允许路径，产品只读测试；W=P/Experiments/AOI/WorldSpatialV1。禁止修改 DSF-A22、Project3D、历史证据、动态默认算法、当前计划作者 T04/T06、第三方、时间轮选择、其他任务。单独卡写范围如下，新增局部项目/compile/精确 friend 仅限相应卡；INT是唯一集成写入者（Integration/PublicFacade、Integration/Deadline 的宿主 partial、所有共享 csproj/合同），其他叶子改不同文件或不同隔离树、合入按依赖串行，不得并发改同一文件。独立席只写 I/tests/Independent/StaticV2 及其 evidence、隔离 mutant 子目录，不接触产品；HYF 仅运行已冻结脚本。
- 共通拟执行命令，先由 ST-C00 测试席实现并冻结 CLI/reject；实际卡替换 ID，模块测试只运行相关 provider 并记录 N/A，整世界卡真实双 provider，禁止伪造第二臂：
  1. cd "$I/Experiments/AOI/WorldSpatialV1"; dotnet run --project tests/Independent/StaticV2/Independent.csproj -c Release -p:DefineConstants=C2_STATIC_TEST -- --card ST-<ID> --provider both --mode positive --report "$e/ST-<ID>-positive.jsonl"
  2. 同命令 --mode negative --report "$e/ST-<ID>-negative.jsonl"；受控非法输入/回滚正确由测试返回 exit0 且 N-ID 断言成立；隔离 mutant 破坏指定功能，期望 exit1 且精确 N-ID 失败；先冻结具体变异，不以随机编译错误或0断言冒充红。配对的真产品版本正例 exit0。只有编译型卡另用 dotnet build 受信/非法消费者，预期明确错误类型。测试先校验实际源、provider ID、fixture/suite SHA、唯一 ID，触发故障须有实际写标记；unknown/空断言/错误绑定立即拒。当前无这些脚本，命令只为验收规格。
- 普通功能席自查+一独立席复核；核心方案须双审。每行指定独立测试责任能力（协调人另行派具体非作者），留 case ID、依赖commit/source SHA、原始输入和真值、实际输出/exit、可定位 N-ID、访问计数与 fault marker、正/负回执和 scoped diff；一项未过不交付。每卡失败只撤本卡局部补丁及尚未成立的下游；旧证据不覆盖；不能单卡发布不完整事务。全部相关源门禁/Release 编译/功能复跑仅在获得实施授权后。
- T04Gate = 当前 T04/T06（含最终集成 gate X08 或等价后续同语义 gate）**真实两 provider、原10红全绿及晚期故障、迁移套件、最终 product/suite SHA** 经独立通过记录；若用户调整 Reference 选型，另确认新的全链最终合同/证据，不擅用旧版。下表 T04Gate 是明确未满足的外部门槛，不由此静态方案自行解锁。

路径缩写（下表以 W 为根；写范围限定这些具体文件）：
- CT=Contracts/Public/{StaticKey.cs（拟新建迁旧定义）,IAoiStaticQueries.cs（拟新建）,StaticZoneChange.cs（拟新建）}；CTP=Contracts/WorldSpatial.Contracts.csproj；SO=Static/StaticObjectView.cs；SI=Static/StaticSpatialIndex.cs；SL=Static/SceneLoader.cs；SP=Static/WorldSpatial.Static.csproj；SM=Static/StaticMembershipDelta.cs（拟新建；唯一类型定义，仅 SP 显式编译，在 A04 内产出真实成员差，SP 不引用 SRP）。
- IN=Integration/StaticIngress/{StaticBakeManifest.cs,StaticHostContext.cs,CheckedStaticSceneImporter.cs,WorldSpatial.StaticIngress.csproj}（均拟新建，作为独立消费者项目仅单向引用 Contracts/A24 与真实宿主配置）；不进入 A24 必须依赖，不调用 Unity。
- SR=StaticObservers/{StaticCellResolver.cs,StaticSubscriptionBook.cs,StaticContributionReducer.cs,StaticObserverReadStore.cs,StaticObserverTransaction.cs,WorldSpatial.StaticObservers.csproj}（均拟新建；独立项目单向依赖 Contracts/Static、通过 SP 读取 SM；SRP 不编译 SM、SP 不反引 SRP；需要共享纯格证明时明示真实引用，不造替身）；SRP=其 csproj。
- H=Integration/PublicFacade/PublicAoiWorld.cs；HB=Integration/PublicFacade/PublicFacadeBatch.cs；HE=Integration/PublicFacade/PublicFacadeHostExtensions.cs；HT=Integration/PublicFacade/StaticObserverHost.cs（拟新建，仅实际统一宿主 partial）；HP=Integration/PublicFacade/WorldSpatial.A24.csproj；DH=Integration/Deadline/DeadlineAoiHost.cs；DP=Integration/Deadline/WorldSpatial.A23.csproj（如共享 partial 实际需要编入时与HP双查；不得复制第二宿主）。共同 H/HT/HB/HE/DH/HP/DP 仅 INT 写。
- PE=Precision/StaticPrecisionEvaluator.cs（拟新建）；PC=Precision/StaticPrecisionCache.cs（拟新建）；PG=Precision/StaticGeometrySource.cs（拟新建）；PP=Precision/WorldSpatial.A16.csproj；LE=Precision/LocalPrecisionEvaluator.cs（最多提炼共用纯证明，不改动态语义）；SG=Geometry/StaticGeometry.cs；不在 Geometry 创建动态 Body 代替静态。
- PB=PresentationBoundary/{StaticZoneTransition.cs,IStaticZoneTransitionConsumer.cs,StaticZonePresentationBoundary.cs,StaticZoneTransitionRecorder.cs,WorldSpatial.A17.csproj}（前四拟新建，保留现有动态）；AB=Integration/StaticPresentation/{DualStreamObserverBinding.cs,WorldSpatial.StaticPresentation.csproj}（均拟新建，可选外部组件，不进 Core 依赖）；A21P=Integration/World/WorldSpatial.A21.csproj；AD=Integration/World/StaticObserverCampaign.cs（拟新建）；AF=Integration/World/WorldFrameDriver.cs。每卡若需调整引用列表只允许列明的对应 csproj；API 扩围/友元新增须先列出具体发往受信程序集、外部测试编译不可访问。

### C/G：单一身份、合同与真实网格入口
|ID及依赖|独占职责、允许文件（I为独立测试）|正例 P-ID 与指定负控 N-ID（真实入口、验收席）|回退单位|
|---|---|---|---|
|ST-C00 无|I/tests/Independent/StaticV2 计划 runner、SHA gate、真值 fixture|runner 按唯一ID/真实引用；N-C00 未知、未注入、错 SHA、0断言都拒；工具验收席|runner与新绑定|
|ST-C01 C00|CT/StaticKey.cs, CTP, SO；唯一身份迁移|合同-only consumer 同Local不同Scene/World/Session/Epoch明确不等，0/负SceneLocal值仍可表示，default记非法标识；N-C01 任一字段漏比或允许静→动态转换，编译/等值红；身份席|单一类型定义及编译项|
|ST-C02 C01|CT/IAoiStaticQueries.cs, StaticZoneChange.cs，CTP；合同只定义不挂 facade|纯消费者真实签名含 typed span/事件，旧 IAoiWorld/EntityHandle 编译原样通过；N-C02 同签名换 EntityHandle、去Version参数，编译红；合同席|新增接口定义|
|ST-G01 C00|IN/StaticBakeManifest.cs, IN项目；世界冻结 grid 定义、纯描述校验|真实 manifest 值校验接受8/16正有限宽、零原点、XZ、version1、原形承诺；N-G01 NaN/0/∞/非零origin/轴错/缺原形承诺拒；几何席|manifest定义|
|ST-G06 G01|IN/StaticHostContext.cs,IN项目；真实 world 绑定配置|通过 context 的受控创建构造真实 PublicAoiWorld，实际 hostOptions 同一份配置创建并冻结 owner/cellWidth；N-G06 外部consumer 不能直接将另一个world与假宽绑定（真实API访问锁定，编译探针）或实际构造用另一宽；适配席|绑定上下文工厂|
|ST-G02 G06/T04Gate|IN/CheckedStaticSceneImporter.cs；带 manifest 的真实受理|真实绑定context的 PublicAoiWorld.ImportStatic被调用一次，实际有效 Tick 提交后从真实 A04 得当前 StaticKey（提交前不可查）；N-G02 两世界跨宽/错版本未调用，既有pending/Version/sceneCount不动；适配席；T04Gate前只可准备/执行受理负例，不能结案或解锁G03，完整正负均绿才签|manifest guard|
|ST-G03 G02|同CheckedStaticSceneImporter.cs；Legacy明确保证|旧包适配器明确保证共同 grid 与原形才调用raw；N-G03 无承诺或错grid且 raw本身可能收，仍由真实适配器拒且计数0；适配席|legacy路径|
|ST-G04 G01|SR/StaticCellResolver.cs, SRP；纯 static 格盒与负/闭边|width8/16, x=-8,负极小,0,8,最大边恰在线，每个CellRect真实范围且 Static 层；N-G04 用动态 Coarse 同号换算/向零取整导致首格红；几何席|格解析|
|ST-G05 G04|同StaticCellResolver.cs；真实非矩形分类|不同 footprint（含未知边界、凹洞）独立格真值，Y/XZ职责明确；N-G05 全外格仍收进矩形、误用宽导致格集合红；几何席|分类入口|

### M/V：真实场景成员与关注格
|ID及依赖|职责/允许文件|P-ID；N-ID（真实入口、验收席）|回退单位|
|---|---|---|---|
|ST-M01 C01/G04及T04的I06/I07同版独立验收|SI, SP, SM；实际导入增量（SM唯一编入SP，A04产生并给SRP单向消费）|真实 CommitStaged 新增普通/Large真实S，凹洞不填；N-M01 只按AABB、遗漏Large实际格，原始四元组差；同一生产 delta 类型只从SP程序集获得，SP先编译、SRP仅正向引用，不得出现反向引用/重复类型；A04席|新增成员delta及SP编译项|
|ST-M02 M01|SI；卸载真实旧S|两包共桶旧key删、邻包不误删；N-M02 先删scene后无法取旧S或扫动态桶，delta红；A04席|旧S保留|
|ST-M03 M02|SI；epoch换代隔离|同scene旧卸载→新导入，同LocalId新epoch，合法0/负场景可查；N-M03 用localID抵消旧新key/错误复用epoch，TryGet旧键仍活即红；A04身份席|代次差量|
|ST-M04 M03|SI；同批净取消与空包边界|新包import→unload净零不增静态Version，空包存在但成员0属有效manifest变化；N-M04 幽灵键或空场景实际变化不增索引版本；A04席|净manifest比较|
|ST-M05 M04|SI；冲突/Abort包装|重复现有scene/非法包拒绝不改变已收操作；Abort保已提交epoch，重载合法走新代；N-M05 重复导入吞错/将旧epoch复活；A04席|拒绝与暂存|
|ST-V01 G05|SR/StaticCellResolver.cs；V/U互斥|可见与预载重叠格只归V；N-V01 两边计数重复或错误V优先；几何席|V/U归类|
|ST-V02 V01|SR/StaticSubscriptionBook.cs,SRP；关注格差与实际视图修订|同矩形新 footprint revision且分类变化正确出差；相同最终格无桶访问；N-V02 仅比矩形漏分类或每帧重扫未变格；A13席|视图差|
|ST-V03 V02|同 StaticSubscriptionBook.cs；正/反向 observer 生命周期|两个observer共享格，取消/新代只换其反查，同批注册取消净零；N-V03 旧observer遗留反查/误删其他；A13席|逆表生命周期|
|ST-V04 V02/M01|同 StaticSubscriptionBook.cs；只读取关注差涉及格|实际格delta只查相关普通桶，未改关注且有成员输入仍处理；N-V04 把无视域差和无成员差混淆导致静态导入无通知，或空帧访问额外桶；A13席|局部调用门槛|
|ST-L01 M01/M02/V04|SI,SR/StaticSubscriptionBook.cs；Large实际占格候选|批量 Query 一组changed cells去重候选，再交实际S得exact贡献；N-L01 一次候选当一次格数或逐格扫全部Large、不相关全扫；空间席|Large批候选路径|

### R/Q：真实状态计数和分入口查询
|ID及依赖|职责/允许文件|P-ID；N-ID（真实入口、验收席）|回退单位|
|---|---|---|---|
|ST-R01 M01/V04/L01|SR/StaticContributionReducer.cs,SRP；单源实际多格贡献|独立从包真实S和V/U比每(Obs,Cell,Key,Band)，同类型多scene；N-R01 重复格/按候选数加、计数差；A15席|单源贡献归约|
|ST-R02 R01|同Reducer；Visible优先和最后可见退出|2→1仍Visible，最后V离且U>0→Preload，U归零→Hidden，直接Visible→Hidden合法；N-R02 第一格离就隐藏或双状态；A15席|区带函数|
|ST-R03 R01/V03/M03|同Reducer；双源同拍贡献去重|同一Tick新增格及成员只算一次末态真实S∩V/U，旧包重载不抵消新旧key；N-R03 简单两delta重复加；A15席|末态双源归约|
|ST-R04 R02/R03|SR/StaticObserverReadStore.cs,SRP；稀疏列表|计数归零只删除对应候选，其他observer和键列表不动；N-R04 清全部/零计数仍可见；A15席|列表维护|
|ST-Q01 M03/T04Gate|HE,HT（拟新）,HP；真A04当前键查找内部桥|提交后TryFindStatic(scene,local)真键，失效/default；N-Q01 跨world/旧epoch/假动态键仍查到；A24席|lookup内部入口|
|ST-Q02 Q01/R04|HT,SR/StaticObserverReadStore.cs,HP；静态单查内部桥|合法远Hidden，无效observer/旧代NotFound，双observer结果不同；N-Q02 混成全Hidden/动态ID误查；A24席|单查|
|ST-Q03 Q02|HT,ReadStore；Visible批查内部桥|空/恰好/不足sentinel不写，Complete 正确集合/Version，无效0/0；N-Q03 截断/返回Preload/失效observer写buf；A24席|Visible批读|
|ST-Q04 Q02|HT,ReadStore；Preload批查内部桥|同 Q03 对真Preload，Visible不混入；N-Q04 可见重复或容量-1误写；A24席|Preload批读|
|ST-Q05 Q03/Q04/T01/T04Gate|HT,HB,H；同版绑定的真实查询内部读面|动态/静态四批均使用公共 PublishedVersion，旧版直到整体安装；N-Q05 用StaticVersion当公共版/暂存读泄漏；A24席|统一读面，公共完整接口仍未启用|

### E：真实静态精判（独立typed入口；不依赖T10-S虚构闭环）
|ID及依赖|职责/允许文件|P-ID；N-ID（真实入口、验收席）|回退单位|
|---|---|---|---|
|ST-E01 C01/G04|PE,PP；按 StaticKey 与 observer 的真实 typed evaluator 签名（旧动态与旧精判测试 API 保留）|真实 Evaluate static typed 调用，完整key，绝不调用动态generation/EntityHandle；N-E01 传EntityHandle、将LocalId拼slot/沿旧动缓存，编译/路径红；A16席|typed入口|
|ST-E02 M01/E01|PG,PP,SG（仅真实shape兼容）；稳定原形对象|真实A04已提交 StaticObjectView→稳定 StaticGeometry，mesh/world vertices 与合法解析原语、零维shape；N-E02 每查new、原mesh丢失/合法点抛异常、溢出假Outside；几何席|冻结原形适配|
|ST-E03 E02/G04|PE,PG,LE（仅共享纯证明），PP；完整格覆盖证明|真实closed AABB全格已在S可证，类型Static/w正确；L/缺格/超限不可证则false不补格；N-E03 虚标完整/用动态w/把洞补满导致错误快路；A16几何席|静态格proof|
|ST-E04 E02/E03|PE,SG（仅如有真实原形兼容缺口）；边界精确结果|实体真L臂命中/凹槽不命中、有限Y不相交，球/合法零维；proof不足调用真实 Intersects(StaticGeometry)，B-build0；N-E04 外接盒替真实/忽略Y/未进入真实几何；A16席|静态精判内核|
|ST-E05 E04|PC,PE,PP；同静态键/完整observer/视域缓存复用|同视觉版本、原形、grid proof复用，改view revision（同粗格也须精判）失效，无关动态Tick不抬静态cache版本；N-E05 动态world版每Tick清缓存或相机变方向仍hit；A16席|缓存匹配|
|ST-E06 E05/M05/V03/T04Gate|PC,PG,HT,HB,HP；已提交生命cache清理|对真实A04与observer已提交生命周期的局部cache首写日志：卸载/重载、新observer世代清局部缓存；Abort未提交或缓存工作域回滚保旧cache；实际整世界异常集成后由T14证明；N-E06 错用epoch/observer代、清全cache、Abort丢旧结果；A16/A24席|生命周期缓存集成|
|ST-E07 E06/Q05/T04Gate|PE,PC,HT,H,HE；外部 view 读账/守卫|真实view.ClassifyCell/Intersects 中读旧态，试探 cache/统计还原，正常成功顶层读计数；N-E07 外部写改变sealed batch、异常污染cache或递归精判无限；A16/A24席|精判读账|
|ST-E08 E07/T01/Q02|HT,HE,HP（真实内部桥可见性只限实际A21与冻结独测程序集）；A24真正静态精判入口|内部 TryEvaluateStaticPrecision(observer,StaticKey,view,out PrecisionResult) 从当前真实A04、当前observer局部候选、该世界static grid及稳定原形访问真实typed evaluator，并返回独立精裁剪；N-E08 用fixture原形/假动态柄、远/失效key仍访问精判、没调用真实A16、调用修改粗zone，独立oracle/path红；A16/A24席|静态精判真实接线，不扩IAoiWorld|

### T：新增静态事务域与逐行为回调
|ID及依赖|职责/允许文件|P-ID；N-ID（真实入口、验收席）|回退单位|
|---|---|---|---|
|ST-T01 C02/Q03/Q04/R04/E06/T04Gate|SR/StaticObserverTransaction.cs,SRP,HT,HB,H,HP,DH,DP；新静态域入统一 prepare/install|实际动静/observer 同Tick，提交前只旧态；全部已预备后同时安装一个Version，两域完整；N-T01 先动后静或发动态再静、准备时调用外部委托；原子席双provider|静态事务桥，不启用完整静态接口|
|ST-T02 T01|HT,HB；新observer首订静默|同批已有obs真实变化、新obs建立最终两种静态列表但首订零批，取消注册无幽灵；N-T02 首订发假变化或误抑已有obs；通知席|基线标记|
|ST-T03 T01/R02|HT,HB；已有observer三态净变|Visible→Preload→Hidden及真实跳转，一个实体每批一次old/new；N-T03 虚构中间态或每格触发一次；通知席|三区净差|
|ST-T04 T03/M03|HT,HB；静态完整键生命周期消息|新epoch相关NotFound→目标、旧相关->NotFound，同LocalID分别记录；N-T04 错合epoch或旧卸载漏消息；通知席|生命周期净差|
|ST-T05 T04/M04|HT,HB；远处/空 manifest 真实版本|未关注键导入/卸载不派消息却公共版依法+1，合法远Hidden与无效NotFound查询区别；N-T05 抑制实际manifest变更版或全场发远消息；通知席|无资源净消息过滤|
|ST-T06 T04/M04/R03|HT,HB；同批净取消和唯一静态批|同批取消无变化/不增版（无其他变），有变化observer一次且实体去重；N-T06 同批先出再入发双消息或版漂移；通知席|批次净化|
|ST-T07 C02/T02/T05/T06/Q05|H,HT,HB,HE；同版双流真实派发入口（不先后承诺）|动态回调查静态最终版，静态回调查动态最终版；分别每obs每流至多一非空批，缺一流不阻另一流；N-T07 双流读不同版、静态延迟到next Tick或先发动态；通知席|双流派发，完整接口仍待总gate|
|ST-T08 T07|H,HT（仅新回调scratch现有租借接线，不改底层）；span借用寿命|两个static订阅者及动态订阅者复制值同版，租约活跃计数归零；N-T08 旧借用复用损坏已复制值或漏释放；通知席|静态借用隔离|
|ST-T09 T07|H,HT,HE；正式回调下一批写与重入 Tick|静/动任一流中 ordinary/Stage静态/动态合法下一批，nested Tick Reentrant，当前两流不变；N-T09 回调写提前发布、嵌套Tick推进；通知席|双流重入|
|ST-T10 T09|H,HT,HE；回调内Abort边界|静/动回调Abort只撤未提交下一批，当前租约和同版另一流仍可读；N-T10 Abort回拨当前版/清派发列表；通知席|Abort接线|
|ST-T11 T09|H,HT；跨流Dispose scope|第一流中Dispose延迟，剩余订阅者/另一流仍读最终版，下一个非回调入口释放；N-T11 流之间提前释放；通知席|生命周期scope|
|ST-T12 T07|H,HT；逐订阅者异常|静态首订阅者抛错，后静态及动态流仍交付；反序同样；N-T12 回滚/吞另一流或重复投递；通知席|异常隔离|
|ST-T13 T07/T04Gate|H,HT,HE；新增 StaticChanged add/remove 外部执行保护|prepare/static getter/footprint/precision外部回调试图增删事件被拒，不改原 handler；callback 正常订阅语义沿既定公开事件合同；N-T13 未 guard 使observer事务中偷偷变订阅；原子席|订阅控制入口|
|ST-T14 T01/T07/E08/V03/R04/T13|HT,HB,H,SR/StaticObserverTransaction.cs,PC；真实新增域晚失败|两个provider原物理票已消费/时钟已推进/新签票，动静都已改成员/反订阅/计数/缓存/待派发（已用 E08 真宿主 typed 精判建立/验证缓存，核真实入口的旧值及恢复命中），再注入静态提交晚失败；旧全部键、静动态版本、读表、cache原值、原票相等、0通知，同目标重新提交真实旧票恰一次；N-T14 漏撤任一静态记录/cache/已排批、只恢复逻辑票或提前通知；独立原子集成席|统一静态事务开关/局部撤销，不覆盖旧T04证据|

### A：真实 typed 静态消费，两个水位与初始化握手
|ID及依赖|职责/允许文件|P-ID；N-ID（真实入口、验收席）|回退单位|
|---|---|---|---|
|ST-A01 C02|PB/StaticZoneTransition.cs,IStaticZoneTransitionConsumer.cs,StaticZonePresentationBoundary.cs,StaticZoneTransitionRecorder.cs,WorldSpatial.A17.csproj；typed静态真实边界|真实 StaticZonePresentationBoundary 收 observer/StaticKey/old/new/version完整副本，一批非法全拒；N-A01 转动态柄/缺字段/半批交付；A17席|typed sink|
|ST-A02 A01/Z01|PB/StaticZonePresentationBoundary.cs,AB/DualStreamObserverBinding.cs,AB项目；双流水位|真实同observer同版两流，静先动/动先静两种顺序均完整；每流重复旧版或同版被抑、另一流不被抑、版本跳无需等待缺的一流；N-A02 共用单lastVersion吞另一流或旧版再发；A17席|独立 stream 水位绑定|
|ST-A03 A02/Q03/Q04/Q05/T02|AB/DualStreamObserverBinding.cs；初始同版四快照握手|先订阅再首Tick，初订静默，四列表 Complete 且同PublishedVersion原子安装外部镜像，baseline双水位；初始化窗口缓存事件仅消费>baseline。容量不足或某一版本不等无安装，重读4份；N-A03 半初始化/只拿一流版本/漏掉>baseline或重播<=baseline；A17席|初始化握手|
|ST-A04 A02/T04|AB/DualStreamObserverBinding.cs；完整资源关联键（只传外部值）|两个世界两场景同localID和旧新epoch、动静同数ID资源分别关联；N-A04 以localID共享资源/旧epoch事件覆盖新生命周期；A17席|关联键设计/映射|
|ST-A05 A02/T12|PB/StaticZonePresentationBoundary.cs,AB/DualStreamObserverBinding.cs；异常消费不回滚/不自动补发|真实consumer第二值抛错，水位已记、旧副本不回滚，重放不补发，对账需求标记、另流仍按自己水位；N-A05 异常清水位造成重复/宣称已全交付/自动重试加载资源；A17席|静态异常与外部标记|
|ST-A06 A03/A04/A05|AB/DualStreamObserverBinding.cs；observer/会话终止|注销只清自身双流水位与外部持有映射，新代/新会话全新基线，其他observer不受影响；N-A06 旧observer水位误抑新代或错误清他人；A17席|生命周期解绑|

### Z/L：真正公共收口和隔离整体验收
|ID及依赖|职责/允许文件|P-ID；N-ID（真实入口，验收席）|回退单位|
|---|---|---|---|
|ST-L02 T14/E08|I/tests/Independent/StaticV2 结构守卫及 SI、SR/StaticSubscriptionBook.cs、SR/StaticContributionReducer.cs、HT 的真实循环 probe（仅C2_STATIC_TEST）；实际访问数|固定同写/关注集，规模M/10M，远处静态、普通动态PoseOnly、无静态变化不扫描静态；独立记录普通桶、Large候选扫描、真S探针、observer/四元组访问、复制元素；N-L02 遍历全静态或全observer但结果一样/按候选数假装格数，structural guard红；独立结构席，不跑耗时/分配|测试计数钩或新增错误路径退回各卡，不声称实际性能提升|
|ST-Z01 C02/T01–T14/Q01–Q05/E01–E08/L02|INT: H/HB/HT/HE/HP,DP（真实需要才）,CT原已冻结，正式挂 IAoiStaticQueries 完整实际实现|外部消费者只走真实完整接口，4查询及StaticChanged同版有真实调用，原动态调用兼容；N-Z01 打开 no-op 事件或给假静态读/缺同版域、缺T04Gate依赖时拒装；公开接口验收席|只撤完整接口启用，不倒退前置局部通过卡|
|ST-Z02 Z01/A01–A06|A21P, AD, AF; 新静态真实 campaign，实际原包/真sink|双场景L、球、Large、跨epoch，两obs多格，版本/真状态/双流净批/真实精判与A17回执，对照独立数学/集合模型；N-Z02 绕A04/A16/A17模拟、漏一事件/用错误包SHA，首差红；几何/观察独立席|仅新增静态campaign，保留原四campaign|
|ST-Z03 Z02/T14/G03/M05/T04Gate|I/tests/Independent/StaticV2 最终集成清单与冻结测试绑定，不改任何已有原始证据|实际选定两真实对照臂（按最终获批T04Gate），旧dynamic A23/A24/A21/R0 全功能真值/旧contract、静态失败复投原票、动静两流不漏，隔离消费者不依AOITest/Unity；N-Z03 仅跑一臂、错源码/证据、测试假接线→拒交付；非作者集成席|定位最小坏卡及尚未通过下游，旧证据保留|

## 6. 验收具体输入与路径约束
每张卡 P-/N- 生成真实输入，待ST-C00将 fixture 实参冻结并逐卡输出，独立席而非作者确定 oracle。统一小fixture：网格8，L={(0,0),(1,0),(0,1)}洞(1,1)，第二场景同局部ID，负格、球五格、多格方体、大于Large阈值的实际不规则格；合法0/负SceneID、LocalID；第三空包、两个世界/同世界不同session、两个不同observer。observerA V={(0,0),(1,0)}, U={(0,1)}、B V={(1,1)}，对L初 A=Visible(v=2)、B Hidden；删一格A仍Visible，删末V但U尚在→Preload，再全离→Hidden；B移至真臂才变化。重复真实占格先唯一化；贡献期望以(Obs,Cell,Key,Band)四元组独立集合算。视域数据变而粗格相同仍应更新精判版本；宽16世界真实静态(1,0)=[16,32]m，非零 origin 与错metadata由 IN 入口拒；完整 proof 不能依 nominal 包围矩形；精判凹槽样例先以关注格让L成为真实局部粗候选，再提供只覆盖洞的独立精确视域，用实际世界坐标 L 两盒并集和独立几何 oracle，不冒充全球精判。真实产品调用证据、实际访问计数、exact expected/actual 和失败阶段须留原始日志。
明确 T04Gate 在当前版本尚未满足，务必使用 ST- 前缀，不与其他计划派工号混用。若具体公共合同语义仍有用户未裁定项（非零原点、Core强制元数据、独立静态宽、二进制转发、消费者自动重试/资源生命周期），本版只承诺上文的保守最小范围、不自动扩大。正式选定范围后双审同一 SHA，所有未执行卡不宣称通过。
