<!-- Remote handoff reference: sanitized copy of the independently approved original technical plan; original SHA256 efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726. Original local evidence directory names and private links have been generalized. This is not a new approval or a byte-identical original. Latest Fish-only Growth V2 supersedes retired Reference paths in T04/T06 V3. -->

# C2 T04/T06 · V3 原子 Tick 实施计划（仅协调人定稿小修；待两席同版确认）

本件只修改计划；基线仍为 DSF-A22 分支 aoi-c2/a22-20261223，HEAD 4d8c66caf6a8b7e5484232595901ebe82012966f，工作区干净。保留 V1 原件 ../T04-T06-AtomicTick-Plan.md（SHA256 6e29f289619294b173c13598db8048fc74c9ee89960125a55f681ce4453207a6），本件替换 V1 全部派工表、重入策略及下文明确细化/变更的技术选择；未冲突的 V1 §1–7（合同、源码清单、原票恢复思路、异常/保守降级总边界及集成 oracle）作为冻结引用。审查同时核两份原件。本件所有子卡未执行；新 SHA 须两位非作者独立通过。本轮不改产品、不提交、不推送、更不启动性能。

## 0. V2 → V3 最小改动（协调人定稿）
V2 冻结原件 ../v2/T04-T06-AtomicTick-Plan-v2.md，SHA256 169b4caece9d90863b33ac760f784d2082678932fec037518e45b1759741b13d。两席 V2 正式 FAIL 集中于 P02 依赖及 S00 编译负控正对照。两轮失败后由协调人定最终小修，不引入新设计、不扩大 47 卡范围。本版保持 V2 所有 B1–B7 闭合设计，以下仅改两项门槛及其图/入口一致性：
1. P01 → P03 → P04 → P05；P02 明确依 P00/P04/P05，使用已经过独立验收的守卫复验静态 getter 全部普通/特殊写入入口。P02 的本卡独测只读纯公开旧态及逐入口重入，不将精判缓存/计数验收塞入 P02；P06 依旧负责临时精判读账（其独测也可在 P02 后补静态 getter 调用精判的联测，不是 P02 解锁条件）。I06/I07 仍依赖 P02，且 P02 不再列入早期并行。P03 独测仅分类冻结/原分类故障，不偷跑静态 getter 或 P04/P05 的重入行为验收。
2. S00 只做源范围批准、来源/四直接链接消费者核查、现有编译合同与内部桥设计审查。S01 等用户明确批准自研 M1 源范围；S01/S02 真正内部接口创建后分别做外部消费者编译拒绝 **与可信友元编译成功正对照**，真实两臂具备内部实现方可验证可见性。S03 依赖两张卡独测通过，不接受不存在的方法导致的空红。除这两项外不改变任务/权限/协议/测试范围。V2 原件及旧评审回执不改。

## 1. 评审来源与问题闭环映射
第一席独立评审一 v1 FAIL，原件 ../../IndependentReview1-T04T06-Review-20261224/first-review.md，SHA 7746da0b684ff260be53bc5f9ceb7e6a3314c45203971331cacbb8b0f1e960c5。第二席独立技术评审同版计划级 PASS（不足双审），../../Resume-TechnicalReview-T10-20261224/t04-t06-review-wangcai.md，SHA 4bd0574baf710573a2628af3b87dcd8b6f28d9953c75a2aff8a68790e83cc9a3。两原件已读。用户授权当前 T04 现有静态批原子性；另立静态身份/观察者公开查、通知、精判接口卡，不混入。通用 AOI 管理的是注册身份、真实位置、运动、空间、观察者；业务对象生成死亡技能及随机轨迹均由外部驱动。

|问题|V2 对应条目|放行依据（不是本轮已经通过）|
|---|---|---|
|B1 卡过粗|§5 的 P/I/G/S/O/X 细卡，逐条入口、故障与负控ID|每卡测试可筛选执行，唯一写者/授权路径、依赖、具体不变式；不能只给总 PASS|
|B2 与独立技术评审重入|§2、P02–P05、X03–X06|受理/准备/精判外部代码都封闭当前批，所有写与特殊入口逐项核；发布通知依旧下一批语义|
|B3 精判隐式写|§2、P06、G06、O06|嵌套合法旧态精判允许返回原结果，副作用隔离；缓存/统计冷暖读和异常对照|
|B4 返回码吞错|§3、I02/I03/G02/G03/G05/O01–O05/O07/S07/X01|各真实调用点状态传播；合法净零与拒绝分辨，独立故障负控|
|B5 预约原因|§4、S04–S10|内部失败来源可区分，相同 Conflict 的可恢复与一致性错误分开验证|
|B6 M1 与跨程序集|§4、S00–S03|已证自研来源，仍以范围确认与内部可见桥为解锁条件；同实例旧票比较|
|B7 成本/证据|§6、X07/X08|区分正常帧遍历、日志、复制数量及原行为的三条扫描，不运行跑分|
|独立技术评审共享文件/物理票|§4/§5|共享宿主与 csproj 一名集成写者；Reference/Fish 都在同实例恢复物理票及原时钟；外层门禁覆盖 A24/A21/R0/A23|

## 2. 外部可执行代码与读语义（取代 V1 P01 泛述）
所有允许写的方法是单写者 API。必须在调用 IStaticSceneData.SceneId/各 getter、IViewFootprint.ClassifyCell、IPrecisionView.Version/ClassifyCell/Intersects **之前**进入外部代码守卫（而不是在第一个 getter 后）。守卫可用小枚举/深度，不增对外签名/枚举。其责任是拒绝可能改变同一 world 的再入，而非禁止一般读取。

|相位／入口|约定|
|---|---|
|Idle 受理|普通写校验并进待提交批；静态包 getter、观察者 footprint 校验、精判 view 访问期间进入 ExternalRead 守卫；外部异常不能污染此前合法写。|
|Tick prepare|封闭当前批，尚未改上次成功状态；从冻结的静态数据与视域物化格，执行容量/版本/几何/受理终态复核；只在此阶段允许必要外部分类。保持现有非恒定 footprint 可拒绝行为（独立测试方 Tick81 红例仍需实际触发）。|
|ExternalRead（Idle受理、prepare、独立精判中的用户实现）|Create/RegisterObserver 返回 default；Remove/SetPosition/SetMotion/InvalidateMotion/SetOrientation/SetShape、UpdateObserver/RemoveObserver、ImportStatic/UnloadStatic、所有 Stage* 返回 Conflict；UpdateLayerCoverage → LayerDecision(Status=Conflict、旧路由/旧版本、0 变化)，CommitPending → 原兼容 Unchanged/0/旧版本；Tick → Reentrant，不消费。FallbackToReference → 已有 Failed、原 provider/时间。AbortPending、Dispose、Changed event add/remove 没有可用失败码，采用 InvalidOperationException（先拒绝，既不清批/释放世界，也不变订阅）；精判的外部回调递归精判返回 false/default，其他读仍允许。任何非法重入被调用方捕获后，外部方法正常回到原执行即可继续；调用方未捕获则按当前受理/准备失败处理。不会把重入写塞进封闭批或意外留到下一次。此为未定义准备/外部委托再入的内部约束，**签名、常规 Idle 和正式 Changed 回调语义不变**；如评审发现历史合同要求明确不同处理，单列待用户确认，不静默改协议。|
|Apply/Install|同步内部工作态，禁止任何外部可执行代码、真实通知、可重入回调。不会从已更新的桶/版本对外读。所有待调用的内部结果检查完成方可到提交点。|
|After publish: Changed|仍按 A00：可正常读已发布版本，写下一批；Abort 仅下一批；Tick Reentrant；Fallback 拒绝；Dispose 延后至已约定下一个非回调入口，不能清掉正派发的借用数据。回调中调用精判仍进入 ExternalRead 守卫，在其 view 返回后恢复正常回调语义。|

**精判是副作用读取。** 普通顶层 TryEvaluatePrecision 成功仍使用/更新 A16 缓存、A05 Body 和公开统计。外部 getter/footprint 正在受理或准备时，重入的合法非递归 TryEvaluatePrecision 以已提交 pose/shape/coverage 进行真实评估，为此次读开局部读账：可查看原缓存（正常判定 hit/miss），对 A16.cache、latestObserverGeneration/latestEntityGeneration、各 Evaluation/Hit/Miss/Invalidation/Proof/Exact 计数及其 Geometry.bodies 与构建/复用/失效计数逐键 first-touch、标量备份；此次调用结束（成功或异常）原子还原，不将试探性缓存或计数写入旧世界。保持返回 verdict/decision/hit/build 真实值，build 本次临时物化可为 true，但持久 B/累计计数未增加，标注为临时读。读取期间递归调用精判返回 false/default 以免无限递归或同键 Add；普通 GetState、批读、静态查、handle、票诊断允许且同旧版。顶层精判的外部 Version/ClassifyCell/Intersects 同样触发该守卫；若 view 在计算中异常，精判自身局部日志回退，不把其计数留在外层事务。通过真 view 委托做冷读、热读及抛错负控，保证未触及的观察者缓存不污染。这个小日志只涵盖实际读触及的键，不复制精判全场缓存；若已有缓存失效整表扫描，按 X07 单列。ObserveGenerations 的每个更新/移除必须记，不能认为缓存只是可随意清空的数据。需要说明这类准备期诊断值只是旧提交数据；正式回调里的普通显式精判仍正常计数。所有普通公开读取默认不改变 in-flight 使用的 scratch；如需同相位读的临时缓冲，按读请求复用独立租约，不把临时对象留进产品业务层。

## 3. 成功/失败分类与真实写结果清单
整批内部故障：放弃待提交命令、退还预留槽（外发代次不得复活）、恢复上次成功的原票/时钟/发布版本/索引/观察者，未通知；用现有 TickStatus.Unchanged，旧时刻不前进，允许同目标时刻重新受理后提交。空成功 Unchanged 可前进时刻。不能使用吞错或仅失败诊断来掩盖世界账未恢复。回调异常发生在已成功发布之后，不回滚。统一发放新世界版本 0/1。

|真实调用和当前风险点|必须明确检查（输错标签即失败，不吞掉）|子卡|
|---|---|---|
|MovementInputStore Commit/Remove/Publish、EntityHandleStore StageCreate/StageRemove/Remap、DenseHandleRows TryAppend/TryRemove|符合最终身份/行态才继续；期望已有命令目标被底层拒绝回滚；净取消出生允许不发布身份；禁止默认柄成功|I01–I05|
|FatRegionBackend.ApplyActual、Register/Remove、CellMembershipIndex|仅成功定义的 outcome 才写；MembershipRejected 等对已核合法输入不是“旧票/无变化”；拒绝在写前/中准确上抛|G01/G02|
|DeadlineLayerPrecision.SyncRouterFromA08 原 void 忽略 ApplyCoverage|检查 LayerDecision.Status 为 Applied/Unchanged；注销不存在须由无登记前态证明合法，否则缺失/Conflict 回滚；显式覆盖调用同样|G03/G04|
|StaticSpatialIndex.CommitStaged bool|区分无 staged/净取消与 Version 耗尽、场景键冲突；场景 unload/import 的内部失败不可假装静态无变化|I06/I07|
|SpatialPublication.Commit/CommitEmptyVersion、Register/Unregister|确保 working、committed、journal、cursor 同步，故障不能 dispatch；仅无净差可 Unchanged；预期正式观察者 unregister 应成功，空不存在不能掩盖漏清|O01/O02/O03/O04|
|SyncBatchObservers 内 subscriptions.ApplyMemberChanges、UpdateObserver+TryGetSubscription、CommitReservedObserver、publication.RegisterObserver、subscriptions.RemoveObserver|检查 Queued 与注册/快照可用性；在有合法目标时非预期状态即回滚；未建立的预留观察者净取消直接释放预留，不误对已发布数据库执行 unregister|O04/O05|
|dispatcher.ApplyVersion/RegisterObserver/RemoveObserver|Applied/Unchanged 及注册生命周期满足合同；Gap/Invalid/Conflict 不可吞，少/错成员需按已有合法明示重建语义或拒绝，不能悄然发布|O05/O07|
|OnMemberFlow: reducer.Establish/Apply、ClearObserver；ReduceCurrentBatch|只有具体状态为成功或合法净零且旧态匹配才继续；期望有记录却缺失不是零差；清无可见实体的 observer reducer 允许已有空状态，不能误撤别的 observer；若 callback 签名为 void，由同步内部错误状态/异常传播到上层唯一回滚区，非外部回调|O06/O07|
|ProcessDueItems、Park/Cancel、RearmFromCertificate|旧身份/旧 token 仅调度消息过滤，当前合法数据的实际重核失败或物理不一致须失败；内部预约服务拒绝另按 §4/S08–S10 保守降级|S04–S10|

## 4. 轮及票据恢复：授权、内部访问和失败原因
S00 已查自研源历史：git log -- Experiments/AOI/GenericDeadlines-M1/Reference/ReferenceDeadlineScheduler.cs 仅 e0d25c7（Add vendor-neutral M1 deadline contract, reference backend and verified test evidence）；M1 README 表述独立自研参考实现，而 Fish TimerWheel.cs 是上游。AGENTS 限制第三方 Vendor/Reference，不默认解冻历史参考实现。协调人须确认 S01 对上述单文件自研实现的必要写范围（S01 在用户明确批准前不解锁；若不批准即阻塞全链，不另写一份冒充）。直接链接此文件的四个 csproj 为 WorldSpatial.A11、GenericDeadlines-M1/Verification/Independent/ref/Ref.csproj、Verification/CodeReview/{CodeReview,RunFromRepository}.csproj；核查四者及 M1 原始正/负 oracle 的生命周期功能档，性能/分配分支不运行。由真实程序集属性 InternalsVisibleTo 或等价项目内部访问声明（具体受信 A11、A12、A23、A24，及仅测试构建的测试程序集）实现最短内部桥：已有适配内可选 Begin/Finish/Rollback 与内部失败原因，不加 IAoiDeadlineScheduler 成员、不让 API 替外部客户倒拨时钟、不使用反射。自研 Reference 与 Fish 在 A11 编入同程序集，M1 公共合同不变；A12 内事务可访问 A11，A23/A24 统一宿主可访问 A12。其他状态域如 A01/A02/A03 等按各自同样机制明确友元声明、生产可见性仍 internal。新增声明只能用于本卡真实依赖；不全库暴露、不改测试成公共后门。S00 只签许可、实际来源/消费者和隔离设计，不能在接口不存在时签收编译负控。S01/S02 各自创建真实 internal 接口、相应可信访问桥后，对同一版真实程序集分别执行：
- trusted 可信友元 caller（实际 A12 事务桥或同名受信测试程序集按实际友元配置），编译同一真实回滚调用并可访问，exit 0；不可用 stub、虚构 API 或反射。
- external 非友元 consumer，用相同依赖版本、相同类型/签名和真实调用，只改变程序集授权身份；预期编译非零且错误定位到同一真实 internal 成员的不可访问诊断（CS0122 或当前编译器确切等价的访问权限诊断，必须记录原文与位置）；CS1061 等“成员不存在”、引用丢失、其他编译错误不合格。
- 两套临时 consumer 仅在 I/tests/Independent/T04T06 下生成，由 §5 --card S01/S02 调用 dotnet build，保存正/负项目内容、真实受信/非受信身份、引用程序集 SHA、调用行、完整退出码/日志；分别记 P-S01.access / N-S01.access、P-S02.access / N-S02.access。S00 不运行此负控。两张卡的原票/旧时钟和访问门禁均通过才放行 S03。

A11 的 TrySchedule/Reschedule/Cancel bool 和 A12 DueUpdateStatus.Conflict 保持不动，新增**仅内部**调用的结果/内部原因（与本次调用一一对应，不是读过时的 LastError）：Capacity、SequenceOrGenerationExhausted、TokenMismatch/OwnerMismatch、InvalidInput、CancelConflict、InconsistentState。原因由实际拒绝分支产生，而非收到 bool=false 后猜测。原票早/相同合规而 Unchanged 是成功，要求实际 appointment 有当前身份、运动修订、有效预约修订和早于证书截止的未来票。可恢复降级仅当合法最终实体，既有原票有效/可精准撤且失败原因属于真实服务能力不可用（容量或票号耗尽），没有发布无票证书、实际覆盖成功：这类失败退到真实重核，确定不能再发票的序列耗尽仍可无预测服务，时钟与其他正常实体不受误撤。StaleGeneration/Motion 若匹配最终末态才是异常不一致；若只是旧消息丢掉即可，禁止使用旧调用撤销新代。重复 owner/旧票失配、非法参数、Cancel/Park 失败、恢复原票失败、当前真实重核失败→数据一致性故障，整批回滚。逻辑预约 sequence 耗尽只可在保证取消旧预约、不碰其他实体且真实重核成功时降级；否则整批失败。序列耗尽既不回绕，也不在失败分支重试到无限。S04–S10 独立用相同对外 Conflict 但不同来源的负控证此区分。

V1 §4 物理撤销方案仍适用：原 instance + 原 identity/epoch/slot/gen/rev，Reference 首写堆索引，Fish 自研适配首写 entry/map/heap/free/now；只失败时还原私 wheel（允许 O(capacity) 失败路径），不能修改上游源码。A12 的预约字典、ready、已取未裁决 token、水位、计数都记；真实轮恢复后同一张原票仍由**同一原 provider 真正交付**，不是伪造票或逻辑时钟代理。S01/S02 先独立验证。时钟在 A24 apply 阶段可用内部未来 tick，但旧公开读不会有外部执行机会；失败恢复物理时钟，不只隐藏它。

## 5. 全部可派工细卡与真实入口定义（替换 V1 的18大卡）
先约定共用必填项，避免每行重复：以下每卡合同=本 V3+V2/V1引用、A00 与基线 SHA；每行正例 P-<ID>、负控 N-<ID> 为必须独立定位的断言标签。未写出测试入口、生成真实负控或尚未定可写范围，卡不得派发。每卡列唯一产品写范围（缩写见下），未列出的任何源、第三方文件、其他 worktree 都不可动。**所有共享宿主与 A23/A24 编译清单/共用类型只由协调人锁定一个集成写者 INT**，表列路径表示 INT 可合入的该卡 diff，不代表多个并发写者。独立叶子若需并行，需协调人从已通过依赖版本另建唯一受限 worktree 并冻结 SHA；不可同时编辑 P。同一个文件的子卡串行，合理一组一次 build；每个子行为有独立 oracle、筛选和回退边界。测试席与实现席不重合，HYF 只执行冻结功能脚本。

未来允许执行的路径（当前计划阶段均**未创建** repo 工作树、脚本或项目）：
- P=<isolated-worktree>：协调人批准后的唯一实施副本，从实际已确认基线/已集成依赖建隔离 worktree；始终先核 git HEAD+所有差异指纹。W=P/Experiments/AOI/WorldSpatialV1；M=P/Experiments/AOI/GenericDeadlines-M1；以下无特殊说明路径均相对 W。每卡允许改其列出的文件；必要的单项目 csproj 或 InternalAccess.cs 仅 S00 所列实际跨程序集依赖，由 INT 控制。不能擅改 DSF-A22。
- I=<同一 v3 目录>/IndependentWork，非作者验证副本；只读产品绑定及证据，允许写自己的测试目录 W/tests/Independent/T04T06 与该例的负控隔离副本，不修改生产文件以得出 PASS。每次测试必须记录源清单 hash、suite hash、编译符号、真实 provider、执行命令、exit、注入 happened marker 与单一 ID。源守卫先通过、不可跳过；负控变异副本经记录并立即停用，不进入 P。
- **拟定可执行入口（需先由 P00 独立测试席实现并门禁验证）**；每卡相同命令，替换表中 ID，真实 API/局部入口见该行。不存在的命令不当作现有工具使用：
  `cd "$I/Experiments/AOI/WorldSpatialV1"; dotnet run --project tests/Independent/T04T06/Independent.csproj -c Release -p:DefineConstants=C2_ATOMIC_TEST -- --card <ID> --provider both --mode positive --report "$e/<ID>-positive.jsonl"`
  `cd "$I/Experiments/AOI/WorldSpatialV1"; dotnet run --project tests/Independent/T04T06/Independent.csproj -c Release -p:DefineConstants=C2_ATOMIC_TEST -- --card <ID> --provider both --mode negative --report "$e/<ID>-negative.jsonl"`
  参数 schema 由 P00 锁定：card 未知/重复、0 条断言、未命中实际故障、builder 错版本/错后端直接拒绝，正常卡按 P-ID/N-ID 唯一打印，对应正例 exit0；负控（故意移除该行为或注入该错误，真正产品修复应拦截）记录 N-ID 与**预定的退出码**，默认故障模拟程序本身验证正确回滚应 exit0；如是隔离 mutant 验证 oracle 会发现错误，则该 mutant 单测预期 exit 1 且必须只有指定 N-ID 或明确关联断言失败，原未变产品不能失败。拒绝混淆这两类。模块卡可只执行相关后端/局部类，报告明确 NotApplicable，不能给不跑的另一臂伪 PASS。运行入口必须真实引用上表这些类/生产代码；不写测试假的 AOI/假的 scheduler。已有 v1、独立测试方测试及 A24/A21/R0 的原证据留存，本套新脚本不替代迁移后的原独立套件。
- **共同验收/回退**：逐卡正负域、基线及最终格/票/版本实际状态，签名独测人由协调人指定非作者，表内验收席是候选能力而不是伪造已派单；失败回退该卡 scoped diff 与其尚未成立的下游，保持其他已验证无关卡/证据。若事务子步骤不可单独发布，只允许单卡局部测试和记录，依赖齐后 X01 整体启用。未获新用户/协调人写授权且双审通过前不创建 worktree、不运行命令、不编码。下表每行 P 与 I 路径表示计划实施、独测树；每卡限定其具体文件，不做额外功能或性能。CSharpGate/Release build/原相关套件是共通门禁，不能取代单卡行为。

### P · 准备、规格与再入隔离
|ID/依赖/具体职责与唯一写路径 P（独测 I）|P-ID 正例及 N-ID 负控／不变式|独立验收入口/席位与回退单位|
|---|---|---|
|P00 无；I/tests/Independent/T04T06，冻结契约、逐卡 runner 与红基线|P-P00 独立测试方原28断言原样保留，真实 Reference/Fish；N-P00 未命中注入/错SHA/0断言/未知卡拒；不改七个API|runner --card P00 首检以及原 atomic-v1.jsonl；独立测试工具席；仅回退新runner/新绑定|
|P01 P00；PublicFacadeBatch、PublicAoiWorld；合法待提交状态/几何末态|P-P01 受理合法连写、静态冻数据、末态范围合法；N-P01 非法最终几何/版本耗尽仍不消费旧时钟，非法单写不损其他命令；原旧读完整|ValidateBatchGeometry/Write/Tick；A24；撤几何预检路径|
|P02 P00/P04/P05；PublicAoiWorld、Static/StaticSpatialIndex、Static/SceneLoader；静态包外部守卫，复用已验普通/控制 guard|P-P02 SceneId/data getter 注册读旧态（纯读，精判临时读账 P06 另验）；N-P02 getter 内调用全部普通写/Stage*/Tick/CommitPending/Abort/Fallback/Dispose/订阅变更（§2枚举，每项子断言），未捕异常后一条失败不吞前批|ImportStatic→真实包自定义getter；A04/A24；仅撤包受理守卫|
|P03 P01；PublicAoiWorld、PublicFacadeBatch、Observers/Subscriptions/{SubscriptionCellResolver,ObserverSubscriptionRegistry}.cs；footprint 冻结，限分类行为|P-P03 Register/Update受理成功，Tick prepare成功后不再调真实 footprint；N-P03 受理成功 Tick81 分类抛错、两边原5红转绿；不提前验外部写/控制重入或静态 getter，真实后段故障仍由 X08 验|IViewFootprint.ClassifyCell 真实 getter/counter + 原独立测试方probe；A24；撤物化接线|
|P04 P03；PublicAoiWorld；普通 mutator 的重入拒绝|P-P04 外部分类器捕捉 Conflict/default 后原合法批照常；N-P04 §2 全部写/Stage*/UpdateLayerCoverage 混进封闭批（逐入口 N-P04.<API>），不可接受|PublicAoiWorld 每个具体 API，选择 ClassifyCell/Version外部回调；A24；撤入口守卫|
|P05 P03/P04；PublicAoiWorld；特殊控制入口重入拒绝|P-P05 GetState/批读仍旧态，§2 nested Tick/Fallback/CommitPending 各自返回既有码；N-P05 Abort/Dispose/event 变更抛错且无状态、捕捉后原批可成功；不释放世界也不丢合法旧订阅|Tick/AbortPending/Dispose/Fallback/CommitPending/event add/remove 逐入口 ；A24；撤控制入口相位守卫|
|P06 P04/P05；Precision/LocalPrecisionEvaluator、Geometry/OnDemandGeometry、PublicFacadeHostExtensions、PublicAoiWorld；外部精判读账|P-P06 准备期间冷/热精判 verdict 与原 committed 独立真值一致，临时读计数/缓存恢复、正常顶层读仍计数；N-P06 只回退 evaluator 不回 Geometry 或忘水位/异常/递归，下一读缓存命中与诊断不等|TryEvaluatePrecision→IPrecisionView.Version/ClassifyCell/Intersects；A16/A24；撤 read-scope 日志|

### I · 句柄/数据/现有静态批（不是新增静态接口）
|ID/依赖/职责与允许写范围 P；独测 I|P-ID；N-ID／不变式|局部入口/验收席与回退单位|
|---|---|---|
|I01 P00；Storage/Handles/EntityHandleStore；预留、失败作废代次|P-I01 同 ID 续注册预留可写不可读；N-I01 撤回 LastIssued 造成旧预留复活，或提交前旧映射泄漏|StageCreate/AbortPending/TryResolveCommitted；A01；槽预留日志|
|I02 I01；Storage/Handles/EntityHandleStore；已承认业务映射安装/恢复|P-I02 同批注销/同 ID 新代后旧柄死；N-I02 Commit 半写 business ID 冲突/错 mapped slot，旧 live 仍可查|StageRemove/Commit/StageRemap；A01；映射日志/安装|
|I03 I01/I02；Storage/Rows/DynamicRowStore、INT:DeadlineAoiHost/PublicFacadeHostExtensions；行号尾换|P-I03 ABCDE 删 B→删 D、改 E，尾换反查；N-I03 第二次删除改尾号后拒绝，hole/tail/row/count 错任一即红|DenseHandleRows.TryRemove/Append；A02；行事务日志|
|I04 I01/I03；MovementInput/MovementInputStore；权威姿态/冷形状回滚|P-I04 pose/rotation/shape 各自更新后读原版直到成功；N-I04 改姿态或体型后故障，恢复原值、PoseVersion/ShapeVersion/backup|Stage/Commit/AbortPending；A03；姿态日志|
|I05 I04；MovementInputStore、INT:PublicFacadeBatch；计划和普通样本合并屏障|P-I05 连续同柄纯位置只需末态持久化，独立验证版本、空间安全同全操作 oracle；N-I05 穿插 SetMotion/Invalidate/形状/生命周期/显式覆盖，错误合并漏撤证/跳格；不强制削弱可观测版本|ApplyEntityOperations、A03 RecordPending；A03/A24；运动日志+仅正确合并|
|I06 P02/P01；Static/StaticSpatialIndex；现有场景包真实成员写/撤|P-I06 卸载重载共桶、多包同局部ID、不规则Large；N-I06 真去除旧 scene、bucket/large 后失败，恢复真实集合/旧key/邻居|CommitStaged；A04；静态成员 undo|
|I07 I06；StaticSpatialIndex、INT:PublicAoiWorld/PublicFacadeBatch；计数/epoch/版本与合法无差|P-I07 import后同批unload净取消无增版；N-I07 Version耗尽或期望存在场景被拒，不能等同false无变更；键不复活|CommitStaged/AbortStaged；A04/A24；静态元信息/结果传播|

### G · 空间事实与证书/cache（I04 原大卡拆分）
|ID/依赖/单一职责及允许写范围 P；独测 I|P-ID；N-ID／不变式|入口/验收席与回退单位|
|---|---|---|
|G01 I04/I05；DynamicBackend/FatRegion/FatRegionBackend.cs；A、真实覆盖记录与旧成员签名|P-G01 同网格扩 A、跨格重建、方向反转；N-G01 ApplyActual 已改 A 后失败，恢复 box/原注册集合/epoch/各计数，不取最终快照猜旧值|ApplyActual/TryGetSnapshot；A08；A08 局部首写账|
|G02 G01；Membership/Delta/CellMembershipIndex.cs（若实际类路径不同先核后冻结）、FatRegionBackend；格↔实体双向集合|P-G02 共享桶增删、空桶移除及恢复；N-G02 第一桶实际写入后第二桶 MembershipRejected，旧邻居和反索引须完整|实际 CellMembershipIndex 成员变更 + ApplyActual；A06；格成员 undo|
|G03 G02；Membership/LayerRouter/DynamicLayerRouter.cs、INT:DeadlineLayerPrecision；Fine/Coarse/Large 路由及返回码|P-G03 路由迁移/净无差；N-G03 ApplyCoverage 拒绝被 SyncRouterFromA08 忽略，真实工作写回必须拒整批|ApplyCoverage/SyncRouterFromA08；A07；路由日志和状态桥|
|G04 G03；INT:DeadlineLayerPrecision、PublicFacadeHostExtensions；显式覆盖与 stale geometry|P-G04 显式覆盖禁用/签名失效后实际路线正确；N-G04 旧显式覆盖重建后失败，原 G/显式映射/version 旧态，不留新旧混用|ApplyLayerCoverageInternal/InvalidateExplicitCoverage；A07/A16；显式覆盖状态|
|G05 I05/G01；Prediction/Safety/SafetyWindowBook.cs、INT:DeadlineAoiHost.SafetyGate；证书生命周期|P-G05 同轨证书维持/撤证/重签；N-G05 撤证或 IssueCertificate 后晚段故障，原证书、各计数、旧真实位姿恢复；不能继续使用错修订|TryGetCertificate/IssueCertificate/RevokeCertificate；A10；证书日志|
|G06 P06/G04；Precision/LocalPrecisionEvaluator、Geometry/OnDemandGeometry、INT:DeadlineLayerPrecision；因实体/观察者状态实写的 cache 清除|P-G06 成功注销/改体型仅失效对应键；N-G06 删除缓存/水位后提交失败恢复相同 hit/miss/body counters 和未触及键，禁止清全缓存假复原|InvalidateEntity/InvalidateObserver + Geometry.Invalidate；A16；事务级缓存失效日志|

### S · 物理时间轮、有效 token 与服务拒绝（严禁上游改动）
|ID/依赖/职责与允许路径 P；独测 I|P-ID；N-ID／不变式|入口/席位与回退单位|
|---|---|---|
|S00 P00 + 用户确认自研M1范围；仅只读授权/真实源码与消费者核查、文档化隔离桥设计；见 §4|P-S00 查四直接消费者及现有合同编译证据，指定明确友元边界；N-S00 缺许可/错来源、任一第三方差异、假参考实现或桥设计暴露给非友元则阻塞；真正编译访问门禁移至 S01/S02|git log、四 csproj、许可原文及桥设计审查；架构评审席；仅撤设计，未获源许可不解锁 S01|
|S01 S00（用户明确批准范围后）；M/Reference/ReferenceDeadlineScheduler.cs、该真实接口必要的受信内部桥/csproj；参考堆物理回滚|P-S01 Schedule/Cancel/Reschedule/Advance/Drain 后 rollback 原 instance 原 ticket == 并按 (due,rev) 真出旧票；N-S01 只改 now / reset / 漏 free/heap/owners 索引、未来旧票不等；另须 §4 P-S01.access/N-S01.access 的真实内部调用编译正对照与非友元不可访问|真实 ReferenceDeadlineScheduler + 两真实 consumer 编译；A11/M1；撤 reference opt-in 局部账及其必要内部桥|
|S02 S00；Deadline/Providers/FishMMODeadlineScheduler.cs、该真实接口必要的受信内部桥/csproj；Fish 物理回滚|P-S02 近轮/远堆/ready、跨 uint wrap/大跳、相同到期顺序与原票身份；N-S02 失败后不恢复 wheel/换 adapter/错误重挂 ready 导致漏票双票；另须 §4 P-S02.access/N-S02.access 的真实内部调用编译正对照与非友元不可访问|真实 Fish scheduler、原 TimerWheel（只读）+ 两真实 consumer 编译；A11；撤 adapter 局部账及其必要内部桥|
|S03 S01/S02；Deadline/EntityDue/EntityDueBook.cs；逻辑预约+ready 恢复|P-S03 Arm→Drain insufficient→真实 ready→失败→原预约和原 ready 行为；N-S03 只还原 appointments 但旧 physical 票/rejected/ready/sequence 错|Arm/Cancel/AdvanceTo/DrainDue；A12；预约簿 undo 桥|
|S04 S03/G05；EntityDueBook、INT:PublicFacadeBatch；已取待裁决 token 与消费一次|P-S04 未被有效输入撤销的原到期票恰一次；N-S04 同 token 第二次投递、只比 dueItems 最大修订误投，拒旧且不侵害其他票|DrainDueInto/ProcessDueItems；A23；pending-due/consumed filter|
|S05 S04/I02/I05；INT:PublicFacadeBatch、EntityDueBook；最终完整实体/运动与预约修订|P-S05 同刻替计划、同修订重签未来票、注销复注册、Invalidate，旧票全部过滤；N-S05 仅比较 motionRevision，未来同修订新票被旧到期处理撤掉|ProcessDueItems/RearmFromCertificate；A23；末态校验规则|
|S06 S04/G02/G03；INT:PublicFacadeBatch；合法当前到期空间拒绝上抛|P-S06 合法当前实体正确重核再发票；N-S06 ApplyActual/路由拒绝后仍 continue，当前真实覆盖缺失不能发布|ProcessDueItems＋真实下游失败；A23；返回值传播|
|S07 S01/S02/S03；M Reference（S00范围内）、Fish adapter、EntityDueBook、已有内部桥；预约内部原因|P-S07 capacity 与 sequence exhaustion、旧 token/owner、非法 due、cancel conflict 来源各正确；N-S07 相同外部 Conflict 两原因不能被合并，未修改公开接口|底层 TrySchedule/TryReschedule/TryCancel→Arm；A11/A12；原因桥|
|S08 S05/S07/G05；INT:DeadlineAoiHost.RearmFromCertificate；仅真正预约可用性拒绝撤当前保证|P-S08 合法现实体容量/序号不可用，只撤其证书及精确匹配旧预约，计数一次；N-S08 取消错票/旧代影响新人，非法/失配 Conflict 假降级|Arm/Reschedule、实际 TryGetAppointment + certificate；A23 双provider；降级判定|
|S09 S08/G02/G03；INT:DeadlineAoiHost/PublicFacadeBatch；降级后真实位置闭合|P-S09 拒签当帧实际格、同批后续样本及下一真实跨格正确，无 PoseOnly；N-S09 只撤证书统计、实际 G 或 router 漏更新、又沿无票窗口跳检|SetPosition/ApplyActual/ProcessDueItems；A23/R0；真实重核接线|
|S10 S07/S08/G05；INT:DeadlineAoiHost、EntityDueBook；Park/Cancel 与早票团队|P-S10 合法静止 park / 早未来票保留；N-S10 Cancel/ Park Conflict（不是合法无票）、过期票/即时票当新证书成功；一致性错进入整批 rollback，不能误撤新票|RearmFromCertificate + Park/Cancel；A12/A23；取消/早票判定|

### O · 发布、订阅、分派、归约（O02 原大卡拆分）
|ID/依赖/职责与允许路径 P；独测 I|P-ID；N-ID／不变式|入口/席位与回退单位|
|---|---|---|
|O01 G02；Publication/SpatialPublication.cs；先完成两份真实桶同步、旧版不泄|P-O01 成员差量后准备完整一致快照；N-O01 第二份桶 SyncWorking 故障，原俩桶全等、pending/可见版本恢复|Commit/ApplyPending/SyncWorking；A18；双桶 prepare/undo|
|O02 O01；SpatialPublication、INT:PublicFacadeBatch；版本及 journal 游标|P-O02 历史满容量正常逐出/净零和纯数据增版；N-O02 AppendJournal/逐出后故障，原 cursor、lastPublishedChanges、版本与历史 ConsumeObserver 恢复|CommitEmptyVersion/ConsumeObserver；A18；版本journal日志|
|O03 O02；SpatialPublication；通知和安装分离|P-O03 仅成功唯一安装后允许 Dispatch；N-O03 A18 局部准备阶段提前派 callback 即使后面回滚也判红|实际 Dispatch/PublicationNotice 记录；A18；静默内部安装入口|
|O04 O02/P03；Observers/Subscriptions/ObserverSubscriptionRegistry、INT:PublicFacadeBatch；观察者注册/注销代次与发布登记|P-O04 预留同批取消不产生正式记录、注销空订阅合法；N-O04 CommitReservedObserver/publication.Register/Unregister 有意失败或缺应有 snapshot，观察者计数/有效柄/旧代/旧游标恢复|Reserve/CommitReservedObserver/RemoveObserver+Set publication record；A13/A18；observer生命周期日志和状态检查|
|O05 O04；ObserverSubscriptionRegistry、INT:PublicFacadeBatch；关注格/成员变更及状态检查|P-O05 更新关注格只处理差、两个观察者共有格；N-O05 ApplyMemberChanges 非 Queued 或 UpdateObserver 后无 snapshot、RemoveObserver 错状态必须回滚，不可只增失败计数|ApplyMemberChanges/UpdateObserver/TryGetSubscription；A13；关注格及成员计数日志|
|O06 O04/G06；Observers/Reducer/ObserverZoneReducer、INT:DeadlineAoiHost.OnMemberFlow；可见/缓冲计数和清除|P-O06 一实体多格 Visible/Preload 互斥，净零保留旧区；N-O06 Establish/Apply 返回失败/第一个观察者清除后第二失败，旧 reducer counts/touched/precision不污染|Establish/Apply/ClearObserver；A15 已有 reducer 功能用例（非新增 A15 任务）+ A24 独测；归约日志和状态传播|
|O07 O05/O06；Observers/Changes/ObserverChangeDispatcher、INT:PublicFacadeBatch/DeadlineAoiHost；真实成员分派与版本一致|P-O07 同版连续差、按合同漏版恢复完整集合；N-O07 dispatcher ApplyVersion/Register/Remove 失败或 void 内部回调吞 reducer 错，旧 source/版本/关注实体状态恢复|ApplyVersion/RegisterObserver/RemoveObserver；A14/A24；dispatcher 日志及错误桥|
|O08 O03/O07；INT:DeadlineAoiHost.ReduceCurrentBatch/PublicFacadeBatch.SyncBatchObservers；暂存净消息|P-O08 同版本一个 changed observer 一次差量，未变化不出；N-O08 已添加第一观察者待交付后下一失败，旧 publishedBatches 尾标恢复、无幽灵|ReduceCurrentBatch + PublishedBatches；A24；待通知日志/尾标|

### X · 唯一整合提交与通知、成本、封口
|ID/依赖/职责与允许路径 P；独测 I|P-ID；N-ID／不变式|入口/席位与回退单位|
|---|---|---|
|X01 全部 P/I/G/S/O；INT:PublicFacadeBatch/PublicAoiWorld/DeadlineAoiHost、A23/A24显式csproj；唯一可见提交点|P-X01 空成功时钟推进且不增版、重复/倒退不消费、普通合法批最多1版；N-X01 局部模块成功先改公开版本/早清日志，之后实写故障必须回旧版|PublicCommitTick/PublishBatchState；A24；先撤整链启用开关|
|X02 X01；INT:PublicAoiWorld.ClearPendingState/Tick；失败丢批与再投|P-X02 已失败时全部输入丢弃、旧 time/version、同目标新批再受理可成功；N-X02 旧预留句柄复用/退时间假失败/重复消耗待提交票|Tick/AbortPending/同刻重试；A24；失败处置接线|
|X03 X01；INT:PublicAoiWorld.DispatchNewBatches；回调内已发布读|P-X03 每订阅者看到相同末态/版本，GetState/get bulk 同步；N-X03 中段读旧/半态或重复通知|Changed/ReadOnlySpan；A24；通知隔离|
|X04 X03；PublicAoiWorld.DispatchBatch/ClearPendingState；回调再入写、Abort、Tick|P-X04 普通及 Stage 写归下一批，回调 Abort 只清下一批，Nested Tick Reentrant；N-X04 消耗当前回调、回拨世界或错丢下一批|Changed→真实 API；A24；下一批边界|
|X05 X03；PublicAoiWorld.DispatchBatch；回调异常隔离|P-X05 首个订阅者抛异常，下一观察者继续读取同新版本；N-X05 误触 T04 整批 rollback/漏发后续|真实 Changed 抛错；A24；异常隔离|
|X06 X03/X04；PublicAoiWorld.Dispose/ThrowIfDisposed/DispatchBatch、ScratchBuffers 现有租约（仅必要接线）；回调内释放/借用寿命|P-X06 Dispose 延后、当前 span 其他订阅者可用、下一非回调入口释放；N-X06 提前 Dispose/租约泄漏/跨回调复用|Changed/Dispose/ActiveCallbackLeaseCount；A24；借用及释放边界|
|X07 X01；I/tests/Independent/T04T06 结构守卫 case 与 P 的本卡真实循环计数内部测试编译点；不运行计时/GC|P-X07 同输入空/稀疏/密集，记录实际访问/复制/日志元素及原有扫描，正常新增全局扫描=0；N-X07 额外遍历但不写日志的 mutant 以及全快照 mutant 必红（§6）|真实 Tick + 计数；独立性能结构席（仅功能断言）；撤本卡测试钩并撤未证明结论|
|X08 X02–X07；I/tests/Independent/T04T06、已有独测迁移工作树（产品只读）；整合红绿封口|P-X08 下列原独立测试方双臂10红全绿、晚段真实 provider 已 Advance/Drain/新票+后续失败等 T04-1..5/T06-1..3 全部；N-X08 只改一个版本/只回逻辑票/只跑一后端/漏注入/错误SHA等分别拒绝，不以总数掩盖红|A24Atomic + A23/A24/A21/R0 功能套件；非作者集成席；退到最小坏卡，关联下游未放行|

### 文件名解析（派工路径，不许按相似文件名放宽）
相对 W：INT 的 PublicFacadeBatch.cs、PublicFacadeHostExtensions.cs、PublicAoiWorld.cs 均在 Integration/PublicFacade/；DeadlineAoiHost.cs、DeadlineLayerPrecision.cs 在 Integration/Deadline/；两个显式编译清单为上述目录 WorldSpatial.A24.csproj、WorldSpatial.A23.csproj。I01–I02 的 EntityHandleStore.cs 位于 Storage/Handles/；I03 的 DynamicRowStore.cs 位于 Storage/Rows/；I04–I05 MovementInputStore.cs 位于 MovementInput/。StaticSpatialIndex.cs、SceneLoader.cs 位于 Static/。G01–06 按表给出的父路径补 .cs，Grid 真实 CellMembershipIndex.cs 已核实在 Membership/Delta/，非测试名。S01 的 Reference 源准确为 M/Reference/ReferenceDeadlineScheduler.cs；EntityDueBook.cs 与 FishMMODeadlineScheduler.cs 路径已逐一给出。O01–03 的 SpatialPublication.cs 位于 Publication/；O04–08 各 observer 模块按表全路径 .cs。InternalAccess.cs / 既有项目属性若新增，只限调用者与被访问者的实际两个程序集，协调人逐项记录；不以全仓库白名单授权。X06 首选现有 ScratchBuffer API；在确认确有缺口、精确文件清单与独立回退点前，仅允许 facade 接线，不允许改 ScratchBuffers 子模块。测试工作树唯一 I、卡选择固定 ID；如需补现有套件迁移，按既有 A24/A21 独立测试席的只读产品边界执行。无需因此另加公开类。S00 仅是授权/真实来源、消费者及桥设计准备卡，不创建回滚方法；S01/S02 真接口存在后才验访问正负编译对照，未解锁不得写。

## 6. 成本结构与最终非性能验收
结构守卫 X07 不仅看日志数。基线和候选独立小规模相同确定性轨迹，固定世界规模 M 与 10M（只为结构观察，例如 32/320 活体，1/10 观察者，N 远预约），三种 Tick：
- 零实体/观察者变化、无到期的正常空帧；一实体改位置且同盒/无格差的稀疏帧；一实体跨格影响少量观察者；按确定实体数量的密集写；另单列真正失败帧（Fish 私轮 O(capacity) 回放）。同时记录 PublishedVersion/真实时间与状态，禁止看计数而忽略功能错。
- 逐组记录实际实体循环访问数、槽/预约扫描次数、观察者循环访问数、实际桶/集合读取和写次数、数组/集合复制元素总数、首写 journal 条数与受影响状态数。既有路径明确标记（不能据此声称优化完）：A12.DrainDue 遍历 appointments 找即时票，A13.ApplyMemberChanges 每格遍历 slots，A18.Dispatch 扫 observer；A16 现有 RemoveEntries 也可全 cache 扫。对相同实际写集，新增**事务框架**自身的访问/复制项不能随无关实体/观察者数增大；已有算法巡检单列，不能新增另一趟世界巡检包装成“日志准备”。密集帧计数随真实写量增长，普通 PoseOnly 不构造空间写账。两个独立结构负控：Mutant-X07-scan 在空帧无日志但触遍全槽；Mutant-X07-copy 在单实体变化复制全部 EntitySnapshot。须观察额外访问/复制导致 N-X07-scan/copy 红，而非仅检测函数名称。既不跑 stopwatch benchmark、分配/性能测量，也不写提升比例。
- S02 失败轮重建单独记录实际回放数量、恢复 receipt 的功能数据；不可把该允许的失败成本摊入所有普通帧。若去掉既有全扫（需要独立容器结构调整），另提最小优化卡，不能借 T04 把时间轮全面重构。
- X08 先逐个卡运行前述选定入口；再运行 v1 §6 集成用例并覆盖独立测试方真实分类器拒绝（28 checks / 两 provider 合计10红原件 SHA 74854f3e35f60d466822476fe66605d7c52b23a2c842f1c2c44680eb77800aad）。**旧红早移到 Prepare 后仍必须出现真实中段注入**：两个 provider 均先真实施行旧票出队、AdvanceTo、新票签发且有真实坐标/成员改写，再在观察者准备接口拒绝；日志证明 before/after 各调用已发生和当前 old ticket 的 Equals，以及最终旧时钟，原票随后恰一次真实 delivery，未来票序正确、通知条数仍0。回滚测试不能用首次非法坐标的受理失败冒充。每个负控需真实被 mutation 或局部错误触发。
- 最终独立隔离副本跑 A23、A24 作者和独立、A21 Geometry/Motion/Observer、R0（迁移已冻结的脚本及命令由相应测试席提供，校验新 suite 指纹，不冒充旧证据）。对应真实 csproj：Integration/Deadline/SelfTest/SelfTest.csproj、Integration/PublicFacade/SelfTest/SelfTest.csproj、Integration/World/SelfTest/SelfTest.csproj、tests/Independent/{A23,A24}/Independent.csproj、tests/Independent/A21/{Geometry,Motion,Observer}/Independent.csproj、tests/Independent/A23/R0/R0.csproj。独立测试具体运行参数按 suite 冻结入口而非猜测 CLI（不替换现有 gate、不可复用旧 hash）；新增 T04T06 采用 §5 精确拟定筛选。编译 A23/A24/A21/A22 仅确认接线（A22 编译不运行），范围化 CSharpGate；不运行任何 Benchmarks/Cloud、性能/分配/校准、Unity、A15 新任务。最终报告附原始日志、实际完整指纹、真实命令+退出码、断言清单、两个 provider ID、故障探针编译开关和未启用时 release 默认构建检查。受影响下游有一项状态未验，整项不准交付；不能因一项失败将所有无关通过卡推倒重做。

### 依赖的关键路径 / 并行许可
第一步 P00 锁定新测试实参和红例；P01 与 S00 分开只读授权/准备，协调人分配不同文件时叶子并行；S00 书面确认之后可分别做 S01/S02，两个 provider 原票恢复与真实内部可访问性正负编译验证均过才能 S03。I01→I02→I03→I04→I05；P01→P03→P04→P05→P02→I06→I07，P02 须等待 P04/P05，不早期并行；P05→P06，P06 精判临时读账独立验证；G01→G02→G03→G04，G05 和 G06 按表依赖。S04→S05→S06，S07 两臂原因核定→S08→S09/S10；O01→O02→O03/O04→O05/O06→O07→O08。每个 INT 卡真实提交前从其他叶子已验证版本冻结绑定；**任何碰同一宿主文件/项目清单的改动串行，由同一 INT 写者整合**。最终 X01→X02/X03→X04/X05/X06→X07/X08。各局部依赖如表更严格，以表为准。依赖未完成只能在 I 写独立测试，不可提前改 P；不以提前完成某子卡为由独立启用不可分割原子提交。项目表逐卡现实状态更新并回读。V3 不授权提交或推送；单卡测试完成保存可恢复局部 diff，在后续明确批准提交时遵守既有单卡规范。

## 7. V3 同版确认门禁
第一席复审核 B1–B7、每张 ID 编写范围/失败不变式/拟定命令与独立性；第二席复审核上一版保守许可及四封口（相位、物理票+时钟、静态范围、INT 单写者）。两位必须确认相同 V3 SHA、所引用 V2/V1 SHA 及仍在 4d8c66c 基线；按协调人决定仅确认 §0 两项定稿闭合及 47 卡未扩大。未双审通过不移交施工；S00 源范围若仍未确认，即使设计双审通过也不解锁 S01。原十红只验证过缺陷，并非本计划已绿。本阶段未修改产品或运行测试/性能，所有“P/N”都是待验收规格。
