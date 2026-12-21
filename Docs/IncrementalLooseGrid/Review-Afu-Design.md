# 阿福｜增量松散双层 XZ 网格独立设计审查与验收清单
2026-12-22 任务；隔离实现，不修改正在执行旧 benchmark 的 AOITest。当前仅设计评审，待实现后核查，不代表运行通过。规范预检：Codex CURRENT digest=46b2cb8320e73cfd，Unity.md 51df4c6e…，exit0。

## 1. 核心正确性约束
```mermaid
flowchart LR
  E[逻辑实体及业务事件] --> Q[QueueUpsert / QueueRemove<br/>slot + generation]
  Q --> D[按slot合并待处理变更]
  D --> F[FlushDirty<br/>主线程提交]
  F --> L[唯一Entry<br/>ActualBounds + FatBounds + Generation]
  L --> S{选择唯一索引层}
  S -->|小| Fine[8m细网格]
  S -->|较大| Coarse[32m粗网格]
  S -->|超大或不可安全索引| Big[大物体集合]
  Camera[真实相机 / 观察者] --> V[保守查询体积]
  V --> Fine
  V --> Coarse
  V --> Big
  Fine --> A[同帧ID去重]
  Coarse --> A
  Big --> A
  A --> B[ActualBounds精确相交]
  B --> C[上层三态/视锥/资源预算<br/>独立于索引松弛]
```
- 每活slot仅有一份权威 Entry/ActualBounds，桶仅存引用或slot，无需复制整份 Bounds。Entry 索引态恰属 fine/coarse/big 一层；可横跨该层多个桶，但每个桶一次，不应将「粗层唯一」误称所有粗对象只占一个桶。若最终实现选择单粗桶方案，需额外证明查询扩张足以覆盖最大粗对象。
- 所有可索引活体 ActualBounds 必须被 FatBounds 完全包含；FatBounds 新建为实际 AABB 每轴向外放宽1m（核对 Unity Bounds.Expand：size 扩张2m 才等于单边1m）。索引XZ覆盖闭区间 floor(min/cellSize) 到 floor(max/cellSize) 所有 cell。触碰边界属于保守候选。
- 移动时 ActualBounds 必须每次更新，即使留在胖盒内、无桶重挂；查询以当前 ActualBounds 的真实3D Bounds.Intersects 为准，不能用旧位置或 FatBounds 完成最终筛选；纯 Y 改变不应产生错误命中。若实现按XYZ是否超胖盒决定重挂，Y越界可产生非必要XZ重挂，只是性能代价，不应冒充XZ语义。
- 对有限且极大坐标/尺寸，先用安全 double 算格跨度，避免 int 或乘积溢出，阈值之外直接 fallback。Query 大范围或超格预算可退化「全活集合精筛」，必须遍历活体，不扫描不存在/已死ID；提前判格预算避免超长循环。NaN/Infinity/负size 的输入策略应明确拒绝或跳过，不能污染索引。
- 阈值判定应基于覆盖桶数（不是单轴长度或面积浮点近似）：fine 进入粗阈值>16，回细<=8；coarse 进入大集合>64，回粗<=32（等号按作者明确契约）。这只是存储策略滞回，与玩家 AOI 可见/预取/隐藏三态无关。阈值之间保持原层；初次新增仍按明确定义选择。大集合直接降细是否允许，应明确；只需保证最终结果正确，不强制最低层。
- 不在每帧扫描全实体以找 dirty；入口直接 push 实际变更，FlushDirty 只处理受影响 slot。若 AOITest 适配器仍扫 N 比较两帧快照，代码与测试必须单独披露「采集成本 O(N)」和「核心增量提交成本」，不能宣称端到端真正 O(dirty)。
- 桶容器最好采用 swapback 删除，Entry 的 key→桶内位置是反向索引。释放某 slot 后，需要同步更新桶尾被交换对象的反向索引；空桶移除或合理缓存，防长期移动造成无限空桶。大集合同理存 reverse index。字典、List 扩容实测才可谈分配，不宣称零GC。

## 2. 事件代际、原子性与查询
```mermaid
flowchart TD
  U[Upsert/Remove slot,generation] --> G{是否过时？}
  G -->|旧代/同代删除墓碑后迟到更新| Drop[拒绝]
  G -->|合法| P[合并同槽待处理事件]
  P --> H[FlushDirty]
  H --> R[依据最终事件移除旧索引]
  R --> B[更新身份/Bounds]
  B --> C[必要时重新注册唯一层]
  C --> Done[快照提交完成]
  Done --> Query[查询与epoch去重]
```
- slot+generation 必须比较已提交和待处理的最高代际。先 Remove(g) 再 Upsert(g) 不得复活；旧 g 的 Remove 不得删除更新代 g+1；同代多次更新按最后合法状态。需明确 generation 值域、比较与溢出约束，不对未声明 wrap 行为作保证。墓碑不能只记待队列，Flush 后也必须阻止滞后同代更新。
- 事件合并限定查询只可看到上一提交或本次完成提交；不允许读到中途移除/注册的部分状态。若单线程同步调用，则文档禁止并发 Query/Flush/reentrant；并发不是本轮默认保证，不额外引入锁。异常时不继续用部分变更状态，应明确输入预验证、fail-fast/rebuild策略。
- 查询每次新的 stamp/epoch，确保多桶跨度同slot仅一次，独立观察域/并发若复用标记会互相踩踏；single-thread query 需在同一调用完成。回绕清标记，后续不遗留上一帧；严格不依赖 HashSet 新建每次分配。
- 先合并更新、注销、重生，然后一次提交，再查询、标记、精筛。若同帧跨层，删除旧层再注册新层；查询结果只包含最新 generation 对应实际 slot。

## 3. 相机与Bounds边界
AOI空间索引仅处理 XZ 粗筛；方向、倾斜、投影并不是网格自身语义。俯视40°真实相机：以有限近/远裁剪的 frustum 与地面高度带/3D可见范围构造保守包围盒，或直接使用有限 frustum 八点 AABB；不能仅以主角色半径裁剪再相机视锥判定，否则在屏幕远端会漏显示。之后 GeometryUtility.TestPlanesAABB 或等价方式做真实 Bounds/frustum 精判。大型对象中心在外、AABB与视锥交叠时仍必须被候选；高度非地面/悬空同理。frustum AABB保守、TestPlanesAABB仍可有边缘假阳性，不宣称绝对精确可见；遮挡另层。预加载与进入/退出的玩家可见性滞回应由每observer独立管理，不借 FatBounds 充当显示缓冲区。

## 4. 可执行验收矩阵
|ID|测试|预期/独立证据|
|---|---|---|
|G01|单对象初始、义务边界、负坐标、0宽/高/深，AABB相切|暴力遍历当前实际Bounds的命中集合，和索引集合精确相等|
|G02|对象在 FatBounds 内高频往返、纯Y移动、尺寸不变/变小|0桶重挂但 ActualBounds 变化实时可查；不得命中旧坐标|
|G03|刚好触胖盒边界、超0.001、瞬移、尺寸增加|胖盒包含时不重挂，超出必须更新；新旧位置精确|
|G04|细层桶数8/9/16/17来回变大变小；粗层32/33/64/65|升降按阈值契约，带内不反复换层（阈值仅索引）；每次强制触发重算胖盒确保确实测到阈值|
|G05|大对象宽跨数千格、长条负坐标、大坐标近边界|安全退fallback且每对象唯一；大查询能找全活对象，无超时/溢出/遍历无界|
|G06|三对象占共同多桶，删中间、换层、再删交换尾对象|反向位置双向一致，桶无幽灵引用、无重复或漏删；空桶回收|
|G07|同槽多 Upsert、Remove(g)后迟到Upsert(g)、g+1重生再Remove(g)|只保留最高合法代际；旧ID不影响新生；flush前后观测符合提交语义|
|G08|跨层/跨格变更后同帧多次Query，不同observer连续查询|单次query唯一结果、互不污染，query仅读已提交快照；模拟stamp rollover|
|G09|空索引/全部死再生、异常/非法参数，超大查询|无死ID/旧桶；有效状态可恢复，明确非法策略|
|G10|倾斜/旋转、透视远端、悬空高实体、中心在屏外但Bounds相交|保守粗筛覆盖真实视锥箱；独立逐实体3D Bounds/frustum oracle；无伪造场景数据|
|G11|0/10/100%移动、同格抖动/高速跨格/密集大对象、随机生灭|固定seed、时间步、同等数据集；分开记录采集/queue、flush、query、精筛、GC和重挂/层变更/fallback数量；重复轮次及尾部P95/P99|
|G12|六旧算法与新算法匹配同一完整 oracle 输入/输出|不以一次平均值概括；只在相同实现边界/硬件/计时口径比较；无实体表现时不当作整帧或真机性能|
|G13|零变更和单条变更，不同N（500/1k/2k/3k/17689）|空flush不扫描所有N；增量实测分离适配器采集开销；不预设理论必然胜Linear|
|G14|多轮移动+生灭，峰值和稳态内存/空桶/墓碑|记录 bucket/entry/大集合容量与实际总数；长期游戏无无限累积；slot有上限时墓碑内存与slot数相关|

验收必须提供源码版本、测试时间、随机种子、场景配置、分组帧数/真实日志、失败用例及限制。静态评审通过不等于 Unity 或生产验证。

## 5. 初始真实草稿静态核查（23:22）
源码 IncrementalLooseGridCandidate.cs：
- 142–241 Queue/Flush：真实Entry及最高代次、死亡墓碑拒绝、dirty同槽合并，主线程提交，不是定时全扫描；新代复用会移除旧索引。Query 在 Flush 之外能读取已提交版本，未引入并发承诺。
- 244–344 Fat/Range/Reindex：Expand(2*margin)、Contains、double floor 与 long 格数除法安全，退化异常胖盒到原始Body，层级只选一处；阈值为闭覆盖格数而非面积。超大范围 fallback。胖盒内缩小暂不强制降级，需直到重新建胖盒才评估，属明确性能取舍。
- 347–420 Members 反向槽，swapback 同步尾对象反向成员，空桶移除进入可复用池；active/large 亦用交换删除。静态上满足唯一层与多桶去重。
- 423–497 Query按有限visit budget 成本过大则活集合线性精筛；多桶同epoch 只试一次 Body.Intersects。**初稿缺陷** epoch 回绕只清 activeEntries，已死墓碑留旧 Stamp，某槽在回绕后复活可恰逢旧 stamp 而漏查；作者现已在 !Alive 激活时 entry.Stamp=0 修复并回读；等待强子执行专项测试。
- 244 ValidBounds 已作者补 extents 有限、非负，避免巨大center的浮点舍入掩盖负extent。
- 502–571 Snapshot Build/Update 兼容层真实扫描 N，无法观察同槽 alive→alive 代际切换（没有代次参数）；现有随机生命周期不会同tick死生，但对外必须注明 snapshot 限制，使用 direct Queue 才保证代际。初稿 ValidateSnapshot 仅数组长度，非法中间Bounds可能清旧或留半批pending；已要求预验证/明确失败恢复契约，待最终修。
- 当前冻结候选作者通知的SHA256 1312b18df2efd590c46ec95d38cafd65bcb3b14ddce1d40c6ea2cd0f2f9c8850，已实际计算确认。这个 SHA 尚非最终合入 SHA。

## 6. 修订回读（23:23）
最终候选当前 SHA256 873544e57939105c5203eed30a5ae872eef206bb56d345c0fb764e3fbedc7a33。已独立读回：
- 激活分支清 Stamp=0；Validation 明确有限非负 extents；Snapshot 在 Build/Update 修改前检查所有活Bounds，非法Bounds不会清空已提交索引或留下部分 pending。
- module-plan.md 记录固定原点、4倍格宽、4/8/16细格灵敏度、同层多桶唯一层；缩小时只有重算Fat才降；正 long generation 严格递增不可 wrap，直接API有代际权威。快照兼容无代次，声明仅跨帧 alive 变化，double scan开销纳入计时。已处理上一版实质和文档风险。
- 静态结构验收：通过（该SHA），仍待强子真实针对性用例与狗子串行Unity同口径benchmark。没有替换、合并或开启新的Unity。尚未验证相机/业务上层集成、线程并发及异常资源耗尽恢复；不以本稿宣称“性能最好”。

## 7. 七文件 Integration 首轮静态复核（23:26，cad508e2…）
预检 CURRENT 46b2cb8320e73cfd、exit0。与已打开的现有 AOITest 逐文件只读 diff；未修改任何现有工程。
- AoiRegistry/Create 原6无参、新float重载追加第7选项，SelectedAoi旧三参保留6、正常AoiDemo新5参含第7；AoiSelector.Draw dynamic Count 支持新下拉；Inspector DrawDefaultInspector自动显示1–32细格宽，改变重置演示世界已有 tooltip。新候选名称不匹配旧 UsesGrid 条件，因此走圆形 AOI，索引本身无义务决定可见区域。
- EntityCatalog Changed 同步发 slot/真实EntityId/Bounds/alive，SetPosition仅实际变化才发，死亡与新生正确；EventMotion 仅遍历选中的 mover，而生命周期随机危险率仍逐槽扫描。旧 CapsuleLeases.MoveDynamic 每次仍扫 active 和全部 N；不能把索引 O(dirty) 当整帧 O(dirty)。
- SelectedAoi 进入增量时按实体真实代次初始化、新事件同步更新 bodies[slot]，该数组正是当前 frustumBounds；换出先Flush再解除订阅、恢复active mask并重建旧索引。query按实际Bounds，真正俯视视锥仍是上层有限观测逻辑，未实现视锥空间粗筛的新功能。
- **阻断项 I1**：外部 Changed 产生更新，若 motion/lifecycle 都关且observer不动，FlushEvents置dirty但Evaluate内部 moving=false，不查实际Query、不更新动态leases；PublishWorld传motion!=null则旧位置不更新。需根据提交事件触发正确动态路径；不能将空闲时每帧全扫当修复。
- **阻断项 I2**：旧 AoiDemo.Smoke.cs:77 要求候选Count==6，Integration 无条件7个，必失败；需保留已存在 legacySmoke 契约或维护用例。旧 benchmark Count-1假设始终7也需明确边界。
- **I3**：RebuildWorldCore/OnDestroy 未主动解除旧 catalog Changed，目前只有选算法退订；旧对象可被GC不是解除订阅契约，应加明确 detach。
- **I4**：SetPosition/TrySetSize 先写 EntityData 再触发 QueueUpsert；极大有限输入导致生成Bounds min/max无穷时 QueueUpsert抛出，目录已改而索引未改。须先验证派生Bounds；不接受异常输入不能破坏状态。
- **I5**：core Shrunk 在 XYZ 任一轴缩小即触发 CanDemote，XZ索引仅Y变化时可能因同帧平移而恰跨桶数阈值，建议以XZ extents缩小作为真实索引尺寸变化的入口。TrySetSize 目前只修改逻辑Bounds，原表现用Config固定高/半径档，不应宣称已支持Boss动态尺寸渲染。
- 以上已逐条通知彪子及阿飞；等待修订和强子用例，不给集成静态通过结论。

## 8. Integration 修订复审（23:29）
AoiDemo.cs SHA597bd45470ee57b72b30e6a2a73113e9d5afb71b4111d329f4f448b68fd26815；SelectedAoi.cs 6ad2168581d23d9507248dffd0fccb12982c9f63dc0d8dd02739a88d7b1f2757；EntityData.cs bebc34d4f1aee2d3a97e44b5b3a665d1afb144d478a5e7870330f759c97186df；集成候选91ddea2cdfed5591dd9a8be831d9607914a65a812418217818576b1dd8f334e1。
- I1：committedEventChanges 驱动 Evaluate 动态租赁/Query/Publish，LateUpdate 阶段补 Flush，静态修复通过。
- I2：legacySmoke 初始化用旧3参6候选；旧benchmark取AoiRegistry.Create().Count，结束RebuildWorldCore(...,true) 恢复事件模式，静态修复通过。
- I3：旧实例 Rebuild/Destroy 均主动 DetachEvents，算法离开时 Flush+Detach，静态修复通过。
- I4：派生Bounds验证在存入EntityData前；重生代次也在合法替换后才推进，静态修复通过。
- I5：确认 XZ Shrunk 策略，纯Y缩小不作为重打包触发。
- 新发现 I6（热切换边缘）：在 motion/lifecycle 全关闭时，事件模式外部移动某槽离开出生格，此后切旧模式，dynamicLeases 因 motion==null、lifecycle==null、eventCandidate==null 为false，Reset+Move(Target)按出生格计算租赁，不按实际当前位置。需持久记录离开规则格的目录，选择真实位置动态租赁直到重建；或明确不支持这类热切换。已通知作者。
- 性能口径风险：同帧Update与LateUpdate二次Evaluate会覆盖早先的租还计数/状态变化/计时；IndexUpdateMs已累加但外部调用者的queue在motionMs计时之外。独立基准应记录实际Queue+Flush，live显示不能宣称毫无遗漏。
- 与生产相机/表现契约区分：旧系统中心点租借与三态判断仍保留，Boss大Bounds跨区域而中心在外时可被索引查询命中但可能未获租约；斜视远端也同理。现有shader/GO高度半径固定Config及出生格纹理键，不保证外部任意坐标移动/动态尺寸渲染。此轮新索引仅逻辑算法的一部分，不声称已修复相机和表现。

## 9. Integration 最终静态回执（23:31）
AoiDemo.cs af414e3404ca674954221e5fc9a40a29e11a76c9bc59751149542e512bab40dc；EntityData.cs 47ea8b1e44ee3a97430c7d18dc667749e30e40be51f1c41fb588b10d9b50b6e4；SelectedAoi.cs 8cfe6a96cf07c7cbfcc794293878c4658559c3507bb9c9e4e2d91f149aa2c6f7；候选 91ddea2cdfed5591dd9a8be831d9607914a65a812418217818576b1dd8f334e1（均实读SHA256）。
- I6修复：目录 Revision 在合法位置、尺寸、死亡/复活发生时自增，Rebuild时重置；旧候选检测未发布的Revision并全量发布最新快照，动态租赁由 Revision!=0 sticky 保证不回到原规则格路径；新事件候选进入时逐活slot登记真实代际，并重读每槽现有Bounds. 静止外部更新后的切换路径修复。
- LateUpdate 再次提交待处理事件/旧快照revision后 invalidation(publishedFrame=-1)，重跑 Evaluate 后 Publish 最新状态。IndexUpdateMs 事件提交累计；晚事件在本演示LateUpdate 之后产生则下一帧处理（主线程、一次同步调用设计，并非无序LateUpdate实时契约）。已明确二次Evaluate的live统计和外部queue计时边界，独立新基准需测。
- 静态结论：上述阻断项全部回读修正，**当前隔离七文件可进入独立串行Unity运行验收**。尚未合入、未开Unity、未测试真实帧/相机/Boss视觉或网络线程。这不是最终功能验收。
