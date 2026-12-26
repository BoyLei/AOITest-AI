# 强子｜12 份独立复审（2026-12-21 22:16 +08:00）

基线 AOITest 879f3fd12bb7c7b9074576b77b3afa54bb4316eb。此为一次独立技术复审，非三人终审或用户验收。本人不是下列报告作者；未运行 Unity 或其他重型测试，无源码改动。分别复核三类图、主要算法路径、示例及证据范围，实测数字对照已有 PerformanceReport.md（由原始 CSV 汇总），不把静态复核称新实测。Mermaid 块计数已检查（3或4/篇）；未在本轮渲染每幅图。

| 报告 | 判定 | 更正/证据边界 |
|---|---|---|
| 01-Linear | 通过证据范围 | 自研非第三方；仅已有 Unity 测试 |
| 02-XZFixedGrid | 通过证据范围 | 自研8m空间格与显示区分开 |
| 03-MirrorGrid2D | 通过证据范围 | 适配器不是 Mirror 网络整套 |
| 04-SpaceHash2 | 通过证据范围 | Linux 52/52 历史记录；非 Unity |
| Horizon | 通过证据范围 | Solver 21/21 与适配器900帧分别标明 |
| Vision | 通过证据范围 | 4/4隔离相机，不是空间候选算法；UI动态球缺口存在 |
| GodotRust | 修订后通过静态范围 | AOI禁用时不产生 previous-current 移除差分；已改 |
| Roost | 通过 API 契约范围 | 原始 Go 源码未取到，不是实现验收 |
| CloudwuAoi | 修订后通过历史/静态范围 | 5/10/20是世界坐标单位；已改 |
| KBEngine | 通过静态范围 | 仅 V8 谓词，不是原生引擎测试 |
| LegendsOfHeroes | 通过静态范围 | 仅谓词模型，负坐标截断需保留说明 |
| Luanti | 通过静态范围 | 全扫描只指 ActiveObject API，不是全引擎 |

## 1. 彪子四篇
- Linear：Core/IAoiMovingCandidate.cs 确认继承 IAoiCandidate；SelectedAoi.cs:20、69–169 保持 EntityCatalog、候选 mark/epoch、根据圆/方区分类与独立全量 oracle。AoiRegistry.cs:59–96 查询逐项 Bounds.Intersects；更新换快照引用，非重建索引。架构/类/查询图正确；候选查询的垂直0.01余量保守，三态和摄像机精判不是同一判定。PerformanceReport 0/10/100% core .623/.618/.623 ms，与报告一致；动态全部采样是相同候选规则的 Unity Editor，并非 IL2CPP。
- XZFixedGrid：AoiRegistry.cs:100–228 确认 Cell=8，x 高32/z低32，max/min Floor 的闭区间覆盖；新旧范围相等不搬桶；改变时扫描旧新范围，只加/删差集；空桶不移除。查询 seen epoch 去重及3D精筛正确。SelectedAoi.cs:155 的显示网格不同，ForceCircle 基准保持统一。core .131/1.692/1.745 ms 一致。图与例子吻合；大/非法 AABB、内存增长仍须另测。
- Mirror：TestMirror/Vendor/Grid2D.cs:10–102 实为 struct、字典 HashSet、固定九邻偏移、ClearNonAlloc 保留历史键；没有单 Remove。MirrorGridCandidate.cs:14–134 中心点格宽32、全局 extents、跨格即清全局后重填而非逐项重定位；方格查询分3×3片，极端或 patchesX > N/9/patchesY 线扫保护。示例31→33跨格，与实际 Floor 相符；core .518/2.177/2.323 ms 一致。原库/适配器/公共分类三层区分正确。
- SpaceHash2：Reference/TestSpaceHash2/Upstream/src/hash2.cs:18–65 构造密集数组、Add池和Clear；:67–189 Has/GetOne 支持环形、等距近邻覆盖；:191–325 Get/GetInRing 可复用列表，距离排序、坐标 clamp，比较器等距不返0。没有 Update/Remove，不能重复 Add 当更新；报告(-1,3)半径6、cell宽8 覆盖 x1..2/y1..3 独立计算成立。三图、MIT-ZARYA 边界、历史 Linux 52/52 与无 Unity 明确；非排名候选。

## 2. 阿福三篇
- Horizon：重新读 Vendor/WorldGrid.cs:24–72 确认 Floor、矩形最近距离、闭半径、采样预测路径。历史隔离项目 /Users/dl/Code/AOI-Camera-Library-Validation-20261219 的 StreamSetSolver.cs:8–58 真正 desired/keep/critical，critical 不乘倍率，预测速度>1；provider和pinned追加 desired，keep.UnionWith(desired)。AOITest adapter 的 HorizonGridCandidate.cs:14–205 双矩形差集、8m格、unindexed补扫、外接圆加2m及真实 Bounds 精筛确实存在。核心 .175/4.329/4.384ms，对照汇总正确。古有21/21 Solver和适配器900样本两类验证，未称完整流送或生产性能。四图合理。
- Vision：Packages/com.mackysoft.vision/Runtime/CullingGroupProxy.cs:181–187、251–300、331–348 确认 Manual 不禁动态球更新，动态仅 UnityEngine.Object 有效，增删先删后加/重算并清计数，非法 key未上界保护；不是 native 引擎算法公开源码。AoiDemo.UI.cs:127–152 的 visionSpheres 一次缓存，AoiDemo.cs:299 才清；全 Assets/AOITest 搜索 UpdateSubjects 仅定义及 README，无调用。作者报告此缺口正确且未夸大为运行确认。各相机组单独计数，不等于 Renderer.enabled 的每相机状态。4/4 隔离原历史证据非动态性能；四图含明确拟议消费层。
- GodotRust：独立重取固定 broadcast.rs blob 20414ed93ad66aaba5a32ba523f273ec9ab8c279。L267–311 周边 SpatialGrid 每快照重建，SnapshotMap桶、floor十字方格、Vec capacity=self.items；L520–691 基线ACK跳过、已认证peer、旧状态决定半径、self补救与 LOD 正确。**阻断勘误**：报告流程 F（AOI禁用）与正常 AOI 分支共同进入 previous-current 移除，伪码同样错误。实际 removed_entity_ids=if aoi_enabled {previous-current} else {Vec::new()}；应分开画并修正文。AOI关闭时所有对象NEAR并保存 current，移除传播另看缓存/包逻辑，不能凭此断言网络不移除对象。buckets 确切声明为 SnapshotMap，正文若称 HashMap 须注明别名来源或改为 SnapshotMap。已通知作者。其余无需重跑，保持原生未编译、非 Unity 边界。

## 3. 旺财四篇及狗子 Cloudwu
- Roost：独立读取 https://pkg.go.dev/github.com/tjbdwanghaibo/roost-kit/spatial，v1.12.6 / MIT / Sep6 2026；文档 L227–229、L235–287、L301–303、L350–413 明确二维 ID、BlockIndex版本、Move/Remove、InterestManager/Cluster以及MaxBlockCount锁分配等契约。示例9,11,10,12,13,11,9在假定<=时双阈值3变、单阈值5变。API 图明确未知私有字段，GitHub原源不可得，不作实现/性能验收，静态依据已独立核；边界等号未知。
- Cloudwu：独立重取固定 aoi.c blob eea7bb095027705357bfbbd742a6b48a4b2d30cf。L279–477 区间明确 is_near 距离平方阈值25，移动标记及version；flush_pair 版本改变、drop或平方距离>400释放，<100回调并移除；gen_pair排自己，未设计 Leave。set_push先记录mode，因此双角色不会因先清 MOVE 而丢 marker_move。用户应留意坐标单位：源码未规定米，报告把5米写成5世界单位（含例和建议），10/20同理。已通知作者。13/13历史 C fixture 仅记录，未重跑，不能当 Unity 时序。
- KBEngine：独立重取 witness.cpp blob bd3bf40151a3f08f8479144bcb28be773c3897e4 L277–471，证实超过512在压缩同步开时强制507+5；外触发器进不回调，内触发器退出不回调，hyst近零有旧外触发器仍 update。NORMAL|LEAVE_PENDING 重新进且有 client mailbox 时可能立即发 LeaveWorldOptimized，再转 ENTER_PENDING。报告已明确非永久净差分；三图及静态复杂度/模型限制成立。
- Legends：独立重取 AOIManagerComponentSystem.cs blob bbf6cd76059f742c8e58d3af0cbfd1bd7c061f97 L7–180，确认 Add先订Enter再Leave再登记自己、未显式排除自身；Remove通知旧leave；同格早退；跨格先通知他人，再计算并交换自己的 Leave/Enter 集合。坐标(float×1000转int)/CellSize为向零截断。报告没有把服务端方格(50世界单位)当摄像机真实视野，模型3/7不当实测。
- Luanti：独立重取 serverenvironment.cpp blob fbebd40f6279f6e2da09e7ac0d69e01adc0c03bf L1226–1298，server/activeobjectmgr.cpp blob 45201778642accefcc6d384f629f3345ee044d06 L158–201。Remove查known IDs，缺失/gone与范围失效分别标志；Add对 m_active_objects.iter() 全遍历，三维距离，玩家半径0无限，observer过滤后查known。普通和玩家半径不是滞回，已说明仅此接口、不是体素block/全引擎。三图合理，历史谓词模型非真引擎。

## 4. 终版回读指纹及复核结论

22:16 回读：GodotRust 的 disabled 单列 removed空、SnapshotMap 说明已修；Cloudwu 单位与双角色局部 mode 快照已明确；Horizon ICellRequestProvider.IsActive 已补；其余作者稿头统一。下列当前文件 SHA256，均在各自限定证据范围内通过本次独立复审，不等于全库实测。

| 文件 | SHA256 | 本人结论 |
|---|---|---|
| 01-Linear.md | `fdc27796b6a4d739e4a3caeff2810d365417141636312fe030d020de691f2500` | 通过限定证据范围 |
| 02-XZFixedGrid.md | `a52b5c3272efdb2ae815c8886c193b7b0e330e2d35419c7c155b211029d9479d` | 通过限定证据范围 |
| 03-MirrorGrid2D.md | `afd0871841ee799570c9c3a94a41896d67e22eecbefbf13f3bfb0b72635ba9fe` | 通过限定证据范围 |
| 04-SpaceHash2.md | `621c1bec98a7b7fcb599b37413ea4a323de113d27b7ff3bc06b46bf670293b89` | 通过限定证据范围 |
| Horizon.md | `1d3a5070d649b28e33ca273f65cf4ccc9830aef1ddb5a2d75908bc9acc917d69` | 通过限定证据范围 |
| Vision.md | `6758b97eea834287d18a2aec22f2334db7b2ccd2407c96705f7f738a0ab16614` | 通过限定证据范围 |
| GodotRust.md | `63d9a9e4cb23068fcbdb958621d4c2e6a94a23c1c37e9c5f4222322a7ccdb5a9` | 通过限定证据范围 |
| Roost.md | `fe921974983052c1de559b2144e62133dccffa320f9131605ccf573fa0cd7b1e` | 通过限定证据范围 |
| CloudwuAoi.md | `502f03a9b50dcf1f5c55803324d3179213c9428fde5de6dfd0cbd4f3f4ad938c` | 通过限定证据范围 |
| KBEngine.md | `fe31aa663919d71775c030d2c7cab2faed0d7cd819ee560d05375756305ea831` | 通过限定证据范围 |
| LegendsOfHeroes.md | `d893eb5ebd67534b914ca673f4ffb2705ffdddacc52a00c64792cdc058c750e9` | 通过限定证据范围 |
| Luanti.md | `7d367f41b016eb5e853198a5d9a6a361407d2942205a7c7fe31fa1e558a93b07` | 通过限定证据范围 |
