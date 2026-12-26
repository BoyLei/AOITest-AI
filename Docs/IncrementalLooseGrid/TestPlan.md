# 增量松散双层XZ网格｜强子独立回归方案
2026-12-21 23:21 +08；Codex preflight CURRENT 46b2cb8320e73cfd / READ_RECEIPT_OK。
仅在本隔离目录准备，AOITest现有工作树及正在运行Unity保持原样。

```mermaid
flowchart LR
 A[固定seed与明确事件序列] --> B[被测 QueueUpsert / QueueRemove]
 A --> C[独立事件账本 slot+generation+真实AABB]
 B --> D[FlushDirty]
 C --> E[按 XYZ 六面独立线性求交集]
 D --> F[Query 结果与层级/dirty统计]
 F --> G[精确集合、无重复、统计约束对照]
 E --> G
 G --> H[失败位置/seed/断言证据]
```

最短调用链：初始构造→QueueUpsert/Remove→FlushDirty→Query→独立线性比较。oracle 不复用索引、不使用 FatBounds、网格坐标或被测 Query 的相交判定；使用真实 min/max 六个比较。统计断言独立检查可观测 dirty/reindex/add/remove 数，不能仅凭计数证明底层没有隐藏扫描，需进一步读实现代码、实际性能测试。

| 分组 | 关键断言 |
|---|---|
| 事件层 | 远处移动/瞬移、最后一次写覆盖多次同slot更新、静止帧 dirty=0、旧代和墓碑拒绝、同批删旧代+建新代、复活不留旧几何、重复删/旧代更新不改变 pending |
| 松散层 | 同slot跨格附近左右横跳始终处于fat：reindex/add/remove=0；真实Bounds之外但fat之内不命中；超出fat时只处理该slot、旧区域不再误中、新区域不漏；相切包含、XYZ均精筛 |
| 双层与fallback | 细层跨两格同slot只回一次；Boss中心不在查询但身体相交；粗层/超大fallback；负坐标/边界；几何扩张和缩小+瞬移产生升级/降级；超大对象删除无悬挂，空索引计数归零 |
| 随机 | seed 89137，混合尺寸、负位置、移动/重生/reject，用独立slot/代次账本按批更新；每批查询局部、旧区/新区、大范围；重复/范围外ID皆拒绝 |

本轮先静态和隔离.NET测试（如果实际源可用）；若采用 Unity 数学 shim，仅为算法逻辑模拟，不称Unity实测；串行合入真正 Unity 后验证原始 Bounds/引擎及性能。预设接口来自彪子：IncrementalLooseGridCandidate，QueueUpsert, QueueRemove, FlushDirty, Query 与公开统计。未运行 Unity。

## 独立隔离实测回执（23:24）
- 使用 Mac 已安装 Unity 2022.3.62f3c1 的真实托管 UnityEngine.CoreModule.dll（Bounds/Vector3），.NET SDK 10.0.404 C#9 编译并执行；无 Unity Engine/Editor 进程，不是 Unity 实机性能数据。
- 被测源是彪子 /tmp/AOI-Incremental-LooseGrid-20261222/IncrementalLooseGridCandidate.cs 的逐字节复制 CandidateCopy.cs。通过源 SHA256 873544e57939105c5203eed30a5ae872eef206bb56d345c0fb764e3fbedc7a33；RegistryStub 仅代替旧 IAoiCandidate 声明/Unity运行时注册，不替代候选算法或 Unity 数学。
- 命令：dotnet restore --ignore-failed-sources -p:NuGetAudit=false；dotnet run --project Validation.csproj --no-restore，退出0，ManagedDllTest.txt：117256个断言、1720次查询，固定seed89137。覆盖强制 epoch 回绕、swap-back、未注册先死亡、Fat内缩小仍保持原层、快照 API 兼容并明确 O(N) discovery。
- AoiLooseGridRegression.cs 和 AoiLooseGridRegressionEditor.cs 均在独立范围 CSharpStyleGate 1/1、0违规，meta已生成。
- 真 Unity 单实例串行入口待阿飞授权合入：将这两个 .cs/.meta 复制到 Assets/Editor/AOITest；退出 PlayMode 保留Editor，菜单 AOITest/Run incremental loose-grid regression，或写 Artifacts/IncrementalLooseGridRegression-20261222/RunRequested.txt；UnityRegression.txt 是正式原生编辑器报告。仅纯索引调用，不保存场景，不触碰用户自定义对象，性能要另跑真实benchmark。若候选源SHA改变，应更新副本并重新核对。

## 技能反复改变大小：新需求追加回执（23:27，覆盖前面的滞留规则）
Lei 确认：真实缩小且fresh fat满足降层阈值，即便仍处于旧fat也须重打包一次；同层缩水和阈值缓冲带仍保持原bucket，避免抖动。此前873544…候选“任意fat内缩水保留旧层”已经被此项覆盖。最新实际固定候选 SHA256 4b3bede61a4456f7882711534808765b9957d0540aaa44695ef920f6fe697375。
- 同一个 slot40/generation7，固定中心72次同层尺寸反复：细层 .5↔2.5，粗层阈值带 14↔18（fresh fat覆盖9↔16细格，低阈值8），超大层1600↔1750；全部 LastDirtyCount=1、LastReindexedCount/LastBucketAdds/LastBucketRemoves=0、ActiveCount=1。真实AABB边界（包括Y）查询在扩大/缩水时正确通断。
- 同中心8轮60↔1跨阈粗/细升降，每次仅重打包一次；1800→60→1在同中心逐次降层，再扩大；缩小并瞬移出fat也降层；旧代gen6删除拒绝，初始gen7删除成功，桶清空。
- 真实 Unity 托管DLL + .NET10 完整重测退出0，118284断言、1838查询、seed89137。结果 ManagedDllSkillResizeNewPolicy.txt；范围CSharpStyleGate 1/1零违规。未更改主项目或启动 Unity，待合入单一Editor做实机复验。

## 最新68832d40核心与集成验收（23:33）
- 核心候选SHA 68832d40a2935960f54543b1db72db3cfbad8814692ff9877d70faa6f817f732。新增纯Y缩小案例：粗层fresh fat9格保留；同尺寸移动到fresh fat4格但原fat容纳，纯Y缩小仍不允许触发XZ降层，真实三维查询立刻更新；真正XZ缩小才降层。新实测退出0，118343断言/1843查询，ManagedDllPureYTest.txt（SHA94512a02781ad367976e3ebb4f8bd75fd3b3c831ca9af37020f44f6f87acf148），核心测试SHA75a8aa96f6e2e0dc509158549ef5f9a66f0996c64d7ba9bfcde9e157766a0d61。
- 新集成测试：AoiLooseGridIntegrationRegression.cs/.meta（目前仅隔离落盘，StyleGate 1/1 零违规）。使用唯一已打开AOITest Unity，在串行运行许可后进入PlayMode、临时真实 AoiDemo + disabled Camera、模拟普通 Update 后事件与 LateUpdate publication；原始demo未改，最后销毁临时对象，验证订阅清理。不保存场景。
- 15检查：旧注册六个不改变顺序、第七追加；无motion/lifecycle时静止零查询、外部移动触发索引/租约/发布；Update后插入尺寸事件，同帧LateUpdate body命中；late瞬移及死亡解绑；重生拒绝旧identity，NaN/极大有限数产生无效Bounds时拒绝、数据/事件不变；退出事件订阅；旧算法外部位置刷新；五个旧算法逐一切换保留真实body/租约（合计旧六算法）；从旧候选detach期间变更再切入event，缓存/索引必须同步；重建和销毁均解绑；逐场景独立六面候选、中心区三态、lease、GameObject绑定/真实中心位置oracle。
- 范围特别说明：现有候选测试支持Boss身体进入候选而中心在AOI外，但表现层仍用中心距离决定三态/创建半径，真实胶囊mesh高度/渲染不在本用例验证范围；不将候选正确性声称为大Boss身体可见正确性。用户若要求完整身体相交驱动租约/显影，设计尚需确认与实现。
- 合入时与核心回归单实例串行：新脚本及meta放 Assets/Editor/AOITest，菜单 AOITest/Run incremental loose-grid integration regression，或写 Artifacts/IncrementalLooseGridRegression-20261222/RunIntegrationRequested.txt，输出 UnityIntegrationRegression.txt。仅主线程安排后运行；当前未启动或编译主工程，因此未标记集成回归通过。
