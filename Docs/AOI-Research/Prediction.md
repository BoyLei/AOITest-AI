# 移动预测设计、迭代与复核

> 资料空间历史快照。保留各阶段当时的结论和文件名，已移除私人链接。可用文件与版本关系见 [归档日志](README.md)。

**当前状态：需求方彪子、独立评审方旺财已对同一份设计双审通过（SHA-256 `5f5e1f0fe19b06853bae99d0b0526cd21979d5ac47768fe2458130bbea81174d`）。以下保留批准前冻结原文；原文中的「拟案」是当时写入的状态，不代表当前状态。产品与性能仍需独立验收，尚未替换原版本。**

# V4.3.1-r4 修订设计：先图、双审、再编码

状态：**拟案，等需求方和独立评审方分别批准**。已有修订尝试是在本流程指令到达前完成的未批准候选，暂停继续修改和正式性能复测。原凍结候选和两次真实性能/反例原始证据保留。修改范围仅预测路线；不改变测试、需求、阈值、V4.3基线、观察者定义以及资源租约，不引入其他空间索引。

## 1. 正常事务：数据与控制流

```mermaid
flowchart TD
    A["BeginObserverFrame：旧发布token失效"] --> B["收到20Hz权威段：RegisterMotionSegment"]
    B --> C{"身份/墓碑/权限/时钟/有限坐标合法？"}
    C -- 否 --> X["拒绝当前单事件；同代乱序失效凭证；不改真实Body、不清此前pending"]
    C -- 是 --> D["上一段已验证端点可以按值复用；校验当前真实端点"]
    D --> E["按代次保留未消费flags及失效版本；同serverTick新authority只能纠正"]
    E --> E1{"权威生产者已明确给出可信时钟映射/相位端点；已验证锚能推导固定sample窗？"}
    E1 -- 否 --> J
    E1 -- 是 --> E2["绑定固定合法窗：priorEnd + deltaServerTick×3；同serverTick不续期"]
    E2 --> F{"预测开启、无待消费flags、同代、当前Fat版本、未到期、无空间pending？"}
    F -- 是 --> G["计算插值两端实际浮点包络；一次完整Fat包含"]
    G --> H{"全部合法t被当前Fat保守包含？"}
    H -- 是 --> I["绑定session、slot/generation、authority、Fat版本；只保存权威段"]
    H -- 否 --> J["保存合法但未认证的段：等待实际sample走完整fallback"]
    F -- 否 --> J
    I --> K["60Hz客户端采样：QueueCertifiedSample(t, sampleTick, motionVersion)"]
    J --> K
    K --> L{"same identity/version；t有限且单调；sample与motion递增；sample在预定固定窗并未到Fat deadline？"}
    L -- 非法 --> X
    L -- 合法但失效 --> M["内部生成真实插值Body；必要时先提升已接受Body pending；原完整QueueMotionUpsert路径"]
    L -- 合法 --> N{"认证仍有效且Fat版本一致，未有空间pending？"}
    N -- 否 --> M
    N -- 是 --> O["只登记Body待提交索引；更新本段最终t及sample/motion版本；不进空间dirty、不逐sample Contains"]
    M --> P["空间pending同槽合并，原因OR"]
    O --> Q["Flush：按最终t生成真实Body/Motion，写入、标记BodyDirty；不重登记"]
    P --> R["Flush：真实Body/Motion写入、完整Fat判定，必要时重登/换层；BodyDirty"]
    R --> R1["成功完整处理后，仅消费对应flags版本；若新失效已到则保留待处理原因"]
    R1 --> S["必要时基于新Fat完整重新认证；实际全路径样本仅在权威生产者明确可信相位/映射时可形成后续锚，不追溯skip"]
    Q --> T0["统一Flush处理此前已接受的全部Body及空间pending"]
    S --> T0
    X --> T0
    T0 --> T["Seal：待处理为空；按实际最终活体Body提交计数，世界快照单次发布"]
    T --> U["两个独立observer读同一token；粗格成员与精确真实Body分别判断，租约不改"]
```

### 关键数据流

- Entry 的 Body/Fat 是权威实际样本和空间登记的唯一镜像；段数据是两个已经收到的真实服务快照，而不是未来预测。t∈[0,1]，Body.center = previousCenter + (currentCenter-previousCenter)*t，size=current.size。

- 每个证书只对应该世界/session、slot/generation、authority、段的服务器时钟、Fat登记版本以及在注册时已知的**固定客户端sample窗**。不得由该段首个迟到sample自行启动3次计时。可信锚只由受信权威输入/客户端插值时钟生产者明确提供的时钟映射，或明确记录且已真实发布的实际段末样本相位provenance建立。例如可信生产者已知该真实20Hz段末端对应客户端sampleTick，或明确声明本次真实样本为固定第三帧相位，才可据其映射末端tick。客户端t数值恰好是1/3、2/3、1，Body位置值等于后续previousBounds、服务器tick相邻、静止或低速浮点同值，都**不能单独证明相位**。旧兼容入口同样必须具有明确可信相位/端点来源；若原签名/调用方无法提供，必须完整fallback，不能特判测试用seed或假推断。需求侧及评审方认可补充独立显式可信映射入口：拟定 RegisterTrustedClockAnchor(slot, generation, serverTick, authorityVersion, endSampleTick)，最终签名由需求与独立测试冻结；入口绑定世界/session、实际权限版本、代次及可信生产者（不是公开网络任意claimed数值），不直接发布Body。保留旧无锚Stable输入和原断言，真实安全fallback会导致其旧skip断言失败，报告为历史缺锚负证据；独立新增具有真实可信锚的192稳定正例，仍要求全部skip，以及同值、迟到首样本、重复tick负例。不可修改旧测试或放宽认证稳定门槛。任意非规范相位、缺锚、时钟跳跃、算术溢出或来源不确定，均不能认证，合法真实sample走完整空间fallback。注册时用既有锚的endSample + 3×(newServerTick-anchorServerTick)经过checked运算得到本段固定窗口[endSample-2,endSample]，只在其内认证，且新serverTick小于Fat prediction deadline。时间窗与Fat期限各自独立校验，不假定两时钟绝对原点相同。相同serverTick更高权限可以产生合法纠正Body，但永久标记该tick为不认证，直至严格更新的serverTick；同tick任何增权限/首样本均不刷新旧窗、锚或期限。首次缺锚完整fallback成功发布后，只有权威生产者明确提供可信时钟映射/真实相位provenance且时间不倒退，才可为严格更新服务器tick建立新锚，不能让同一旧段追溯skip。若既有锚存在但样本超窗，不能借迟到sample重置锚；需可信时钟重新同步或走完整fallback。旧authority/重复/降序/非法t拒绝；同代乱序失效旧证书，不污染新代。

- 正常采样仅更新本段的最新合法t及版本、Body待处理标识；实际Body/Motion在Flush写。普通死亡、新代、非认证更新或新段遇到已接受的待写Body时，先提升为旧空间pending并按原语义合并，避免新段覆盖前一已接受真实样本。已Seal帧不可改；Begin后旧帧失效。

- flags必须按真实身份管理：每代次维护未消费原因掩码与单调失效版本；每次收到失效（包括相同bit重来）合并并推进版本，认证立即取消；同一未提交实际空间pending的多段原因OR。注册、Reject、没有实际sample、Abort/Stop观察跟踪均不清它；Abort仍保留原接受事件/失效，同时清旧证书、缓存引用和时钟锚。只有合法样本进完整空间路径且同身份的Flush真实Body和必要索引更新成功后，才按该待处理动作捕获的失效版本清对应未消费原因；如果更新版本已到达，则保持未消费原因留下一合法sample处理，不能清更新的相同bit。已消费的旧原因不永久继承；当事务内已有Flush成功后新失效独立进入下个pending。为报告同一事务所有实际处理原因，单独保留诊断OR，不用作永久未消费flags。死亡/换代明确清旧身份而不清新代未消费原因；旧代迟到拒绝不污染新代，Reset清全部。无实际sample不虚构Body、不制造重登；下一合法sample完整fallback。拒绝只结束本输入，统一Flush/Seal继续处理此前所有合法积压。

- 非有限/恶意t/身份或版本，不允许先创建实体/提升pending再失败。紧邻注册的Entry引用只在同index、slot、generation、session一致且未死亡/换代时复用；所有生命周期变更、Abort/Stop/Reset/世界切换主动使其失效，不是凭slot直接信任。注册验证权威入口、世界代次、端点；旧session提交拒绝，新会话不能复用旧cert。不能靠外部声称“已认证”。

- 认证端点证明：对有限float t∈[0,1]，每轴同一浮点插值表达式单调；取实际表达式端点中心最小/最大，分别减/加同一extent，得到保守包络。Fat.min≤包络.min、Fat.max≥包络.max的六轴界值一次完整比较。非有限值比较必须失败。不能通过构造中心尺寸合并AABB再反算而发生舍入缩小。后续样本不执行完整空间包含，仅版本/时钟验证；若不满足则必须完整fallback。

- 当前提案的限制：本次不改观察者Journal和格成员规则，不使用新DenseArray/Burst，不消除真实BodyDirty或原精确判定。真实Unity环境仍需独立执行，云端只是实际C#核心配Unity替身。没有相机/表现租约性能的直接结果。

## 2. 代际、冲突、生命周期

```mermaid
stateDiagram-v2
    [*] --> Unregistered
    Unregistered --> RegisteredUnsafe: 合法权威段
    RegisteredUnsafe --> Certified: 当前Fat内端点包络通过
    RegisteredUnsafe --> SpatialPending: 合法sample走完整fallback
    Certified --> BodyPending: 合法真实sample
    BodyPending --> BodyPending: 同帧后续合法sample coalesce
    BodyPending --> Certified: Flush真实Body写入
    BodyPending --> SpatialPending: 普通更新/新段/死亡提升并合并
    Certified --> RegisteredUnsafe: flags/期限/新段/Fat版本不匹配
    SpatialPending --> RegisteredUnsafe: Flush后安全索引
    RegisteredUnsafe --> Tombstone: 死亡提交
    Certified --> Tombstone: 死亡提交
    SpatialPending --> Tombstone: 死亡提交
    Tombstone --> RegisteredUnsafe: 严格较新generation的合法代次
    Tombstone --> Tombstone: 同代与旧代拒绝
```

同一世界提交中间可多次Flush：真实写入次数分别计；最终发布一次按活代及最后真实Body计数。已完成Body的死亡不计最终活体发布。入口skip是该次合法sample没有进入空间队列/完整contains；若随后因冲突被提升，则实际空间入队另计，最终独立守恒按最终归属，不把入口skip冒充最终节约。

## 3. 时钟锚和失效消费专项

```mermaid
flowchart TD
    A["新权威段"] --> B{"与前段同serverTick？"}
    B -- 是 --> C["更高authority仅完整fallback；固定时钟锚/Deadline不续期"]
    B -- 否 --> D{"存在同身份/session、生产者明确可信映射/真实相位的时钟锚？"}
    D -- 否 --> E["本段不认证；合法样本走完整路径"]
    D -- 是 --> F["checked推导固定窗 end=anchorEnd+3ΔserverTick"]
    F --> G{"当前段尚未Fat到期；sampleTick在固定窗？"}
    G -- 是 --> H["具备时间前提，仍需完整Fat包络认证"]
    G -- 否 --> E
    C --> E
    E --> I["完整Flush成功且生产者明确提供可信映射/真实相位"]
    I --> J["仅在严格更新的serverTick、可信相位来源明确时建后续锚；仅t/Body相等不是来源，未知或过窗不重锚"]
    K["收到新flags或同代乱序"] --> L["未消费mask OR；失效版本++；旧认证失效"]
    L --> M{"本次有合法实际sample？"}
    M -- 否/Reject/Abort --> N["保留原因；不虚构Body；统一Flush已接受事件"]
    M -- 是 --> O["完整空间fallback；pending携带身份、flags及捕获失效版本"]
    O --> P{"完整Flush成功且捕获版本等于当前失效版本？"}
    P -- 是 --> Q["消费对应mask；诊断OR保留；未来新事件重新记录"]
    P -- 否 --> N
    R["死亡/换代"] --> S["清旧身份flags/anchor/cache；新代独立"]
```

## 4. 成本和预期减少

| 阶段 | 旧候选实际工作结构 | 修订预期（常见稳定路径；非实测时延） |
|---|---|---|
| Register，每20Hz/段 | entries+pending常各一次哈希；完整复制段；previous/current全校验；两个完整Fat端点Contains | entries一次；仅不存在Entry/SpatialQueued才查pending；可按center/extents相等复用已验证前点；当前点仍完整验证；原位设置段；一次保守包络的完整Fat比较 |
| QueueCertifiedSample，每60Hz | 每样本entries一次；校验；生成Body和Motion、写入Next字段；标记Body队列 | 刚注册且同索引实例、相同slot/current generation/session一致可用已确认Entry引用（删除、换代、Abort/Stop、Reset/世界切换失效，仍执行身份/时钟/代次）；否则entries一次；只记录最终合法t/version，延后Body/Motion构建；仅同一事务重复样本时真正减少重复构建，常态每实体每帧1样本只是移动阶段而非减少总计算；不查pending除冲突，不做完整Fat比较 |
| Flush（稳定） | Body-only列表每项直接写Body/Motion；BodyDirty；计数 | 同一真实最终Body/Motion现场生成一次、写入、BodyDirty；保持每实体真实写及最终发布计数；没有entries/pending查找或Contains；释放待处理标志。 |
| 完整fallback/登记 | 旧兼容入口、pending合并、原Fat判定/层/格；可能重新认证 | 同原语义，额外必要flags合并；每次真正完整检查计数，只有实际必要重新认证；不试图掩盖成本 |
| Seal与观察者 | 原Journal发布、两个op观察者 | 不变；已发布token与真实精确候选不变 |

复杂度：令S=实际收到新段数、M=客户端真实输入样本数，U=本事务最终合法唯一活体Body项，F=需完整空间路径的唯一项，C=实际格成员增删，Q=观察者消费增量/查询代价。期望 O(S+M+U+F+C+Q)，常数为哈希均摊；仍需要 O(U) 真实发布与观察者BodyDirty，绝不是把M样本从游戏逻辑删除。大世界极端哈希冲突、重层、巨大查询fallback维持原复杂度上界。每活动实体额外段字段和可复用Body待处理引用列表，报告驻留/峰值与实际GC，不以理论零GC代替测量。

## 5. 真实旧证据及门槛

同一云端实际ABBA、12,000配对、未发生Unity实际调度：
| 17,689满移 | V4.3 | 原候选r4 | 说明 |
|---|---:|---:|---|
| Queue mean ms | 0.913943 | 1.942914 | 主要退化，认证和样本整理过重 |
| Flush mean ms | 1.234014 | 1.385300 | 即使空间队列大减仍慢；实际Body发布/缓存压力不能省 |
| Full mean ms | 2.281176 | 3.504420 | +53.62%，失败 |
| Full P95 ms | 3.003594 | 5.558174 | +85.05%，失败 |
| 完整Contains总数 | 7,719,791 | 6,656,733 | -13.77%，包含一次段认证及真实fallback |
| 空间enqueue总数 | 7,719,791 | 406,789 | -94.73%，入口skip 7,313,002 |

初始功能稳定192合法样本，实际enqueue/processed/Contains全0；真实Body写及最终发布192。新未批准修订尝试的自测：同样3612+31248断言PASS，50/100/200ms窗口每2160样本：1900入口skip，enqueue284，总Contains从2256降至1606，0窗保持0skip；两个独立新增反例在自测中得到Teleport|Unknown、sample6–12 skip0。**这些是自测结果，不是独立验收，更不是新端到端性能**。

批准门槛不变：两个评审人先明确认可流程/数据真值、失效、复杂度和计数；新增显式可信锚的生产、构建、验证与传递必须完整计入E2E实际成本（不允许从测试oracle免费提供锚、提前在未计时阶段构建），统一真实20Hz/60Hz生产协议及配对输入；随后产品才能继续。强子独立原冻结正测试、两故障反例、全部同机相同负载ABBA重跑；原负证据与真实源SHA必须保留。mean、P95均不退化且实际提升；若未达，功能与性能分别报告失败/通过，继续走图先审的迭代，不能放宽阈值。P99/GC、驻留/峰值、精确与粗格候选、资源实际代价分别列明。Unity/Player另验。

## 后续独立验收与修订（现行状态索引）

### 可信锚实现与第二轮实测

- AOI-00431-r4-TrustedAnchor-Builder.zip：原实际冻结源码、构建者自测与旧无锚原断言失败证据，SHA-256 `90a01893d913c14bb6ed52362d44f4239e9edbf2219934ac3ddc09b15a79cd37`。独立新增可信192全部真实跳过空间入队/完整Fat判定，真实Body写入192；无锚192全部走安全完整路径。原无可信锚断言照原样失败并保留，不将其解释为通过。

- 正式同环境ABBA 12,000配对：17,689满移动 V4.3 → 可信锚r4，完整均值 2.053713→3.626337 ms，P95 2.510677→6.302611 ms；25个组合17个未通过性能目标。完整Contains下降49.44%，未抵销入口及其他成本。云端托管真实索引与几何替身，**不是Unity/Player、相机或真实租约/渲染实测**。上一轮实际性能和原始数据完整保留，详见 版本与性能报告。

### 已验收的局部正确性修复（不代表性能改善）

- AOI-00431-r4-TransactionDiagnostics-Provenance-FlowReview.md：两张Mermaid局部修正图和数据不变量，设计同版双审通过，SHA-256 `7f820af52ad877b8d2663663441b5fed34e3d1e16ebfbb8cf3bb14e7bedeb3d0`。

- AOI-00431-r4-LocalFix-Builder.zip：局部修正独立源码、精确补丁及真实自测日志，SHA-256 `2b3ea093cc4de726817f5892ea532ce26992d748e6eec7ce218a1b890bec2e33`。强子独立6/6通过，旺财源代码复审通过，需求验收通过。实际普通Upsert后旧时钟锚拒绝且真实Body2保持；同事务两Flush，最后一Flush诊断None、最终事务OR仍保留Teleport。原可信Clock 2414、Extended 31345检查、两个Flags专项及Abort13独立通过。原性能样本所用6源未改，本局部正确性版本未重新跑性能，不能沿用旧性能作新性能结论；待最终用户验收。

### 最小性能实验（实现/源码复审/独立功能通过，端到端性能FAIL）

- AOI-00431-r4-MinimalPerformance-FlowReview.md：最终图和真实阶段归因，SHA-256 `1866dc4d4ac15b0d6585d561e5f7e53998af0d63865d9cfe1d3472bad9cbf879`。需求方与独立评审均已通过同版，独立接口/测试已冻结。本轮实现生命周期受限的内部Entry引用句柄减少实际哈希、同段同Fat版本保守包络证明结果缓存、入口重复验证合并；保持真实Body、固定时间窗、flags、生命周期与完整fallback。所有绑定/缓存维护/释放及生产工作实计时；本次完整性能实测未达标，保留研究，不替换默认；详细原始证据见下方。

- AOI-00431-r4-MinimalPerf-Builder.zip：最终最小性能候选源码、module-plan / changes / review / tests / next-round、M1/M2/M3局部检查点和9项集成自测证据（均exit 0），SHA-256 `bc3ca074706c49381f6ad20899c58fca1fed0ee25eb2770b4acd642028754453`。M1生命句柄92项扩展局部断言，M2几何证明41断言，M3真实校验计数局部检查；可信时钟锚旧兼容、事务OR与真实Body来源修复保持，独立源码静态review通过；独立6套旧回归及最终双审R4HandleReviewed 138断言5/5通过，初稿测试错误前提4/5原失败证据保留；真实性能ABBA已完整结束、性能FAIL，详见下方独立原始证据和需求决策。未改LocalFix或Mac/Git。

### 需求契约与有效历史证据

- AOITest-00431-r3-PerformanceAttribution.zip：r3实际性能细粒度归因原件，SHA-256 `2b2ed5dc0930ec2b368e672bb315fbdb32f89749615f6666a8a0753e7952628e`，历史研究不充当新候选性能。

- AOITest-V4.3.1-r4-Reviewed-Contract-DRAFT.zip：r4已审历史草案，SHA-256 `e88fd751ec4b426a9517200c4704b4edf36bc244f350ec2a5ee34cbc23e2781f`，仅保留演进，不作为当前冻结契约。

- AOITest-V4.3.1-r4-Frozen-Requirements.zip：冻结正式需求、接口／测试计划与历史报告模板，SHA-256 `a006635a570fa3f2a2257de679f6195b178e19cc0f82eea784029bc6478d7dd6`。

- TrustedClock.Revision2.Frozen.md：补充明确可信时钟锚、固定窗口及旧缺锚负证据的正式冻结契约，SHA-256 `54906b48b41298173d04770e300528c8bff8623f05cc8569d5fc12d7375d01e6`。

- IndependentLocalAcceptance.md：LocalFix 独立功能验收报告（6/6，两个原失败反例修复，未重测性能），SHA-256 `c0d906ea42b02f3c65d7d67c61720ce2a6d95f3a714951fb1b69100bcb182d9c`。

## 最小性能实验｜独立终验（强子）

R4-Minimal-Independent-Evidence-6e84133deaf34d8b993eed4c649e571b.zip（3,734,645 B；SHA-256 `703c5ed5abd9f5b2083dbb517dde88e9b1081171444d9da7370afb292a9d26cb`，原始24,000计时、12,000计数诊断、75组汇总、5,475项指标、源码摘要、冻结测试及原失败日志。）

**功能通过，严格整体性能不通过。** 旧6套回归独立全部PASS，新句柄5组138断言PASS；旧初稿几何前提错误的4/5日志保留，不替换历史。真实同机ABBA 12,000配对真值一致，25组合19项性能不达标，exit3。17,689满移平均2.198749→3.605600 ms，P95 3.019625→5.754169 ms，P99 4.816189→6.642303 ms；普通空间入队7,719,791→404,380，全部Contains→3,903,398，实际认证skip7,315,411（与上一可信锚版计数完全相同）。实际入口hash查找全12,000行0，满移绑定查找1827、生产cache访问7,719,791，包络证明2,513,434，无实际几何缓存命中（专项已证明真实同Fat缓存有效，但共同真实轨迹没有同段同Fat再次满足认证门槛的调用）；真实Body仍写入7,719,791次。Queue .892414→1.912652 ms，Flush 1.171721→1.505512 ms；线程建模分配14.45→26.42MB，驻留估计9.23→19.05MB。云Linux托管真实产品源码，非Mac Unity实机、非真实相机/租约。保留研究成果，**不推荐预测作为默认路线，不替换生产**。报告在ZIP `Run/Independent-Minimal-Acceptance.md`。

## 最小性能实验需求决策及关键指标

- AOI-00431-r4-RequirementDecision.md：实测后的正式需求侧决策，SHA-256 `862fcc45af698da425d433cdefd8054b9b62042abe90bb8ec2b685ec1f4a8ccf`，保留研究、不替换V4.3默认。完整原始独立证据见上方同SHA归档；用户追加的零命中核查见下方专项实证。

| 17,689满移，480配对帧 | V4.3 | 最小r4 |
| --- | ---: | ---: |
| E2E mean ms | 2.198749 | 3.605600 |
| P95 ms | 3.019625 | 5.754169 |
| Queue mean ms | 0.892414 | 1.912652 |
| Flush mean ms | 1.171721 | 1.505512 |
| Observer mean ms | 0.097484 | 0.127266 |
| 驻留估计 B | 9,226,424 | 19,053,552 |
| 480帧空间实际入队 | 7,719,791 | 404,380 |
| 480帧完整Contains | 7,719,791 | 3,903,398 |

25组合19项mean/P95硬门槛失败；满移E2E平均+63.98%、P95+90.56%。入口MotionEntryLookup实测0，说明生命句柄确实消除了相关哈希；包络完整检查2,513,434，CacheHits实测0。用户要求的零命中专项已独立核查：完整12,000行实际证据表明只有20Hz sub0产生4,214,037次几何证明，后续sub1/2使用既有认证证书，不重复进入Certify。隔离真实五模式500实体诊断中，满移44,566个有效合格键均唯一，revisit、unexpected miss、false hit全部0；逐行非计时行为匹配原版。专项本来就能证实同段同Fat几何缓存的命中和Fat变化重证，因此真实负载零命中并非本次轨迹中发现的缓存Bug，而是没有可复用几何证明的重复合格调用。不能以减少空间队列或哈希宣称性能通过。维持当前V4.3默认，不改候选、不覆盖已有证据；暂缓本路线进一步微优化。云端Linux真实索引与Unity几何替身；非真实Unity Camera、租约、Player或GPU性能。

## 追加验证：真实负载的几何缓存0命中是否是Bug？

Cache-Audit-Evidence-1da95a5d62a14907bede451be39dc383.zip（110,556 B，SHA-256 `90c8f449f83f5b4d7f8b96c337a0716c967cad9b8601c8a73ae65b42e7b6f7f6`，隔离仅诊断计数补丁、五模式实际CSV和console）。

500实体×五模式、真实20/60Hz生产驱动300帧（含预热），1200正式采样×46个非计时/非内存字段与原C0完全相同。满移实际注册46,492次，40,767首次合格几何证明均成功；5,725被flags/时钟窗/预测到期等前置门槛挡住。普通fallback Flush 7,977次，3,799此时新获资格、首次证明成功，其余4,178阻断。独立key (slot,gen,authority,tick,session,FatRevision) 共44,566份，重复合格key为0、应命中却MISS为0、错误HIT也为0；该负载实际Body-only 129,899次，不进入重复CertifySegment。轻移4,396、Boss1,348、死生4,388，同样全部唯一。专项已测试同段同Fat的失败证明重复命中及真实Fat变化重新证明，所以生产0命中不是此轨迹上的缓存错误。**正常样本使用段认证证书，不等于再次调用几何证明结果缓存；后者未获真实收益。** 原冻结源未改，报告 `Cache-Audit-Report.md`；诊断额外计时不作性能比较。

## V4.3.1-r5 固定预测窗口（200ms）｜实现候选

在旧r4真实性能未达标的基础上，新需求保留移动预测，将普通50ms权威同步改为原登记Fat内真实端点廉价安全检查，而非重新生成速度×时间/运动扫掠。默认半开[seedTick,seedTick+4)，到期/实际越界/硬非线性/身份及会话时钟失效才完整更新；实际每个Body仍更新，精确视野仍按真实Bounds。设计与接口已双审。

- 冻结需求：FixedWindow.Revision3.Requirements-a5079778726b4afca8cc0dd11c720aa1.md · SHA 435539075330e7c0afff021fa21d260da09d541b29f993dee10a3164e74cadc4

- 冻结接口：FixedWindow.Revision3.Interface-55bc19a86df74d66bb45f99e9653386a.md · SHA b20cba5c29bdd8a7a86d2a2a0d040fce9db528886735c0c3baba8c0b76b075d4

- 双审通过设计流程图：AOI-00431-r5-FixedPredictionWindow-FlowReview-f3c403f7242e4d7b91ae57adf4133bce.md · SHA 30cb35de34dba12a8b46632db80984d580d076cc2d7e39ed7a335d9ac7b1be95

- 历史初版及局部源码/功能清单证据：AOI-00431-r5-FixedWindow-Builder-b43c9202e70a45f597a7f93d4f0d571a.zip · SHA 1bc6d4468c5353ee7fc9fd9285001fc14054adb92e85754b8aa98fb5eac182d7（初版实现98断言PASS，但独立实证Abort/Stop后旧预测plan可被新session复用；不作为最终候选。）

- 当前 SessionFix 最终候选：AOI-00431-r5-FixedWindow-SessionFix-43406954c87141c4a419fd92f971040e.zip · SHA cb8099c6ab9849d33e3a4b029941981d2bc38a0842f07e7714ebf052745ced67（原图不变，四源定向PlanSession懒失效；七源hash清单、独立于产品的实现方局部198断言/集成98断言均PASS；强子独立59+6982+217断言通过；旧pending保留、同Fat不强制重登记。生产真实Forced snap明确非线性、普通连续标签不盲目更新计划。）

当前功能回归已通过，最终源码评审和同条件端到端ABBA性能待完整验收。尚无真实Unity场景、租约或GPU性能结论，不更换V4.3默认；保留旧r4/初版已知失败证据，绝不以局部减少完整预测次数等同总体性能提升。

## R5固定200ms窗｜最终独立验收（强子）

R5-FixedWindow-Independent-Evidence-810e766fb1e1451ca4d8f0ee9f179720.zip（3,791,544 B，SHA-256 `09ff11d7e6feefb84e69f59dff25f5a33d3fbe593f2e9b4bdda1a7bd44536f7d`；完整旧负门、初冻Abort/Stop真实失败、修订后功能复验、原始24,000计时与12,000诊断、75组/6,000指标及正式报告）。

**固定窗功能通过：** 独立59+6,982+217断言通过；64实体在seed0至tick3仅64完整预测计划，廉价比较/前点复用累计192，实际Reindex保持64、deadline保持4。tick4重新64计划（总128），新deadline8、实际Body逐sample更新，双observer真值正确。初冻Abort/Stop真实旧计划泄漏（full0、due4）已修复为新session实际full+1、due5；真正非线性显式拒绝假插值而提交实际Body，普通安全Forced/技能/速度/纠偏标签不影响既有计划。原真实r4负控制普通三tick完整旧包络proof 192，不能冒充旧完整预测构建次数。

**完整同期性能FAIL：** 12,000对齐真值全部一致，25聚合组合20未达严格mean/P95目标，exit3。17,689满移mean2.601721→3.956973 ms，P95 4.223716→7.262245 ms，P99 7.107577→9.252904 ms。实际完整计划666,182、廉价端点及前点复用各1,893,692；真实入队7,719,791→716,152，全部Contains 7,719,791→5,989,006，认证跳过7,003,639，真实Body仍写/发表7,719,791。Queue 1.024788→2.072149 ms，Flush 1.430281→1.715276 ms；驻留估计9.23→19.64MB。**每200ms四次同步一次完整计划确实兑现，但净成本仍退化。保留研究，不替换V4.3默认。** 云端真实.NET C#源码+Unity最小数学替身，不是本机Unity真实视锥或租约。

### R5 性能差距按帧拆分｜独立复算，不是新一轮跑分

17,689 实体满移，两个重复共 480 帧；每三个客户端帧只有第一帧接收服务器同步。B/C/Q 三份 CSV 逐字节核对原证据包，12,000 个配对键和六个共同输入/真值字段一致。下表每组 160 帧；单事件成本为两版本 Queue 总时差除以该组实际输入数，不是单函数耗时。

| 帧类型 | Queue 平均：V4.3 → R5（ms） | Queue P95：V4.3 → R5（ms） | Queue 额外 ns/输入 | R5 回退：均值 / P95 / 最大 |
|---|---:|---:|---:|---:|
| 接包帧 | 1.053 → 3.088 | 1.646 → 3.481 | +124.91 | 303.31 / 304 / 304 |
| 第一采样帧 | 1.005 → 1.582 | 1.543 → 2.010 | +36.13 | 0 / 0 / 0 |
| 第二采样帧 | 1.017 → 1.546 | 1.550 → 1.968 | +33.12 | 0 / 0 / 0 |

**需要填平的平均差距为 1.355251 ms/帧。** 只将接包帧的 Queue 降至基线，按占全部帧的 1/3 加权，只省 0.678649 ms/帧；即使其 Queue 变成零，也最多省 1.029494 ms/帧。若只让接包帧整个端到端耗时降至同期基线，也还差 0.148395 ms/帧。以上为其他阶段不变的算术反事实，不是优化实测。

两类无包采样帧均只有 4.5 次空间入队/帧，完整预测、廉价端点检查、回退计数为零；同期 Flush 各省 0.322 / 0.394 ms。下一步保留完整计时边界，分别量化生产者分派及普通采样登记；这些数据不能把差距直接归因于某个函数。

### R5 四块计时口径｜同输入定向诊断

- 共用适配：两侧从同一权威坐标准备客户端样本、做公共插值。V4.3 接包/普通两相 0.337 / 0.332 / 0.362 ms；R5 0.331 / 0.342 / 0.342 ms。接包帧另有约 0.22 ms 的模拟快照生成，两侧一致；它不是真实接包、解码或算法时间。真实网络成本未测。

- 候选专属适配：外层句柄及版本查表、装配、分派与锚管理算适配；实际进入索引的句柄校验、运动命令注册与预测计算算算法。当前嵌套探针的适配残差与计时开销同量级，单独耗时不可可靠量化，不能把残差写成已定位瓶颈。

- 算法入口和核心：空计时校正后的入口抽样估计（接包/普通两相，ns/输入）V4.3 为 78 / 68 / 81，R5 为 177 / 50 / 52；接包相入口明显偏重，普通相本身不慢。Flush、重登记与观察者结果另列；历史 Queue、Flush 均含部分外层或测试器，不能直接叫纯算法。

- 整体端到端：定向诊断与原 17,689 满移数据的 480 帧同输入及双观察者真值通过。新探针不替代原同期 ABBA（2.601721 → 3.956973 ms、20/25 未达），不替换 V4.3 默认。后续对照独立列适配、实际算法及全链路，不能把候选必需工作提前移出计时。

基线和第一轮交叉探针证据（源码、样本、复算脚本）：AOITest-R5-Scope-Baseline-Probe.zip。

### 强子｜R5 只读代码审查：性能预算与最小验证

本轮目标：保留 200ms 移动预测及真实坐标语义，只判断“同包注册与首样本合并”和“安全续期复用”是否值得改。复算原始证据，未改产品代码、未跑新性能矩阵。

**先看预算。** 冻结 17,689 满移 E2E：V4.3 2.601721 → R5 3.956973 ms/帧，需追回 1.355251 ms；P95 4.223716 → 7.262245 ms，要按原始整帧分位数复核。接包相只占三分之一，仅优化该相要省 4.065753 ms/接包帧。接包相 Queue 即使归零也只省全帧 1.029494 ms；接包 Queue+Flush 合计 6.182073 ms，其他不变时需降到 2.116320 ms，已低于原同相 V4.3 的 2.574471 ms。只融入口不能独自过关。

- **A｜同包注册 + 首样本融合。** `Certified.cs` 的两个真实入口都做句柄有效性与事务检查，符合已绑定、有序、线性等共同前提时，可在一次调用里复用已经验证的身份与上下文。不要声称省下实体字典查找：原 480 帧 MotionEntryLookups 是 0。160 个接包帧共 2,607,945 个活体输入、2,830,240 行模型包计数、1,827 次绑定尝试；原 CSV 未单列精确融合资格，2,607,945 是上限（若单独填总缺口，平均每个都至少省约 249ns，而 Queue 全归零仍不足）。

- **B｜续期复用。** `FixedPlan.cs` 已在到期时清旧证明，`Prediction.cs` 已在旧 Fat 仍覆盖新范围时复用原 Fat。优先提用同一次 Flush 已验证的同一真实 Body 和同一 Fat revision，避免重复 Contains；其余仍用最新权威速度、目标点、真实插值端点和原始权威端点验证，绝不直接延旧窗或重入误差容忍。663,698 次成功续期是宽上限，包含失效后重建，不全符合条件；就算全部符合，要单独填缺口也需每次省约 980ns，若只有 25% 可复用则需约 3.92µs。

**最小对照，等候选后执行。** 旧 R5、仅 A、仅 B 分开；一项没过不和另一项合并掩盖。输入仍是已有 20Hz 权威轨迹和 60Hz 样本，同一实际事件回放、两个观察者及 200ms 配置。用一个 17,689 满移组、两个重复同机 ABBA（每次预热 60 帧、采 120 或 240 帧），留真实整帧旧口径、新四块分层，并将实际执行计数与稀疏计时分离；不用空调用、无效模拟收益或挪出计时的候选工作充当加速。计融合实际命中和回退原因、可信续期复用/重建、真正少的 Bounds 检查/空间更新。全帧 mean/P95 对照同轮 V4.3；先用计数乘上每次实测收益与预算对照，若最乐观上界都不够且无另一条实测补足，不扩大改动。正式判定保留功能与原性能硬门槛；候选尚未通过。

**行为对照。** 普通已绑定同包注册后首样本，合法注册但首样本非法（不得把旧语义改为一起回滚）；同一事务存在 BodyPending/SpatialQueued 时切新 authority 和两次 Flush、失效原因累积；迟到/乱序/同 tick 高 authority、同槽换代、Abort/Stop/Reset、无时钟锚或真正不连续；到期真实 Body 变化、速度方向变化但仍在旧 Fat、跨边界/Boss 或尺寸变动、浮点实际 t=1 与权威端点不等。逐帧对比接受/拒绝、真实 Body、Fat/截止时钟、发布和双观察者真值；性能物理计数允许按预期下降，不能要求所有计数列都一样。

## R5 需求侧最终签核

AOI-00431-r5-RequirementDecision-b506fc4f637048e3ba9a2b4d3dab0dd0.md · SHA-256 `615ef496103737d662f62b2876f4aad759f8bd4cdb803e6503c0988a5ac7446f`（原文，已核实际可访问）。

**需求功能通过、性能失败，保留研究而不启用。** 200ms固定窗口实际兑现；满移Space enqueue降低90.7%，但Queue净增1.047361ms占端到端净差约77.3%，总Contains 5,989,006已包括1,893,692次实际廉价端点比较，并不等同完整重算次数666,182；剩余具体来源及未单独插桩的限制详见正式需求决策。没有证据支持仅减少Contains即可弥补整体成本。25组合20未达性能目标；继续保持V4.3默认，当前不再改代码或重跑。原始独立证据见上一节，避免重复文件副本。
