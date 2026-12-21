# AOI 20份源码调研｜阿飞终审与验收索引

**2026-12-21 22:18（UTC+8）｜基线 AOITest 879f3fd12bb7c7b9074576b77b3afa54bb4316eb。** 20份作者报告（18候选库、2自研基准）全部按冻结文档复核；每份至少三位非作者独立审核，阿飞再逐篇核查源码关键路径、证据边界、数字与互审修订。此为报告审查，不是新增引擎跑测或用户验收。

## 1. 逐篇终审（按证据范围）

| 报告／作者 | 三人以上复核 | 证据等级 | 阿飞终审核对及结论 | 项目建议 |
|---|---|---|---|---|
| [01-Linear](01-Linear.md)／彪子 | 阿福、狗子、强子 | Unity动态实测 | 通过本项报告证据范围：AoiRegistry.LinearCandidate 引用交换与 Bounds.Intersects；SelectedAoi 的 epoch 和三态分类。已纠正位置刷新与颜色变化混淆。 | 动态首版候选 |
| [02-XZFixedGrid](02-XZFixedGrid.md)／彪子 | 阿福、狗子、强子 | Unity动态实测 | 通过本项报告证据范围：8m多格登记、新旧边界差集、List.Remove、seen/epoch；保守闭边界和回绕清表已补。 | 静态地表优先对比 |
| [03-MirrorGrid2D](03-MirrorGrid2D.md)／彪子 | 阿福、狗子、强子 | Unity动态实测：适配器 | 通过本项报告证据范围：原 Grid2D 固定9邻、ClearNonAlloc留桶；适配32m中心、跨格全重建、宽范围回退。 | 借分桶，非直接移植 |
| [04-SpaceHash2](04-SpaceHash2.md)／彪子 | 阿福、狗子、强子 | 历史 Linux .NET 52/52 | 通过本项报告证据范围：密集格数组、List池、夹紧与环查询；原库无Remove/Update，等距比较器风险有源。 | 学习近邻与复用 |
| [NetOctree](NetOctree.md)／强子 | 彪子、狗子、旺财 | Unity动态实测：点树适配 | 通过本项报告证据范围：核 PointOctreeNode，移动 Remove/Add、扩张节点盒与精确距离，真实 Bounds二筛；类嵌套及流程词已修。 | 当前动态负载不推荐 |
| [UnityOctree](UnityOctree.md)／强子 | 彪子、狗子、旺财 | Unity动态实测：点树适配 | 通过本项报告证据范围：ClosestPoint 平方距离剪枝，区别 NetOctree；移动 Remove/Add、保守球及精筛。 | 稀疏3D待另测 |
| [NativeTrees](NativeTrees.md)／强子 | 彪子、狗子、旺财 | 原始部分源码静态；依赖未验 | 通过本项报告证据范围：两个 native hash 容器、位编码AABB跨桶；内部计数标志与零容量风险；未取得完整查询partial。 | 借位编码；不纳入排名 |
| [OrthoTree](OrthoTree.md)／强子 | 彪子、狗子、旺财 | 历史 Linux C++ 正确性 | 通过本项报告证据范围：固定头文件验证 maxElementNoInNode=5、RangeSearch 根覆盖与DFS；夹具严格球过滤及92,850检查。 | 借Morton与全覆盖收集 |
| [Nanoflann](Nanoflann.md)／强子 | 彪子、狗子、旺财 | 历史 Linux C++ 正确性 | 通过本项报告证据范围：RadiusResultSet严格 dist<radius；preorder连续节点、近支递归和远侧下界；92,850为静态点测试。 | 借连续布局/剪枝 |
| [Horizon](Horizon.md)／阿福 | 彪子、强子、旺财 | Unity动态实测：WorldGrid适配；历史Solver测试 | 通过本项报告证据范围：WorldGrid 圆格枚举；原 StreamSetSolver desired/keep/critical、预测和provider IsActive已核。 | 借预取与驻留，不借完整流送 |
| [Vision](Vision.md)／阿福 | 彪子、强子、旺财 | 历史Unity真实相机；非空间索引 | 通过本项报告证据范围：CullingGroup 包装与多相机分组；实际 UpdateSubjects 只有定义无调用，动态球滞后为静态缺口。 | 作为独立诊断；先修球同步 |
| [GodotRust](GodotRust.md)／阿福 | 彪子、强子、旺财 | 固定 Rust 源码静态 | 通过本项报告证据范围：SpatialGrid每广播重建、旧新集合与半径滞回、每peer缓存/ACK/预算；AOI禁用时移除差分为空已修。 | 借差分/节流；非客户端方案 |
| [FishNet](FishNet.md)／狗子 | 阿福、彪子、旺财 | 历史Unity网络夹具（联合14/14） | 通过本项报告证据范围：DistanceCondition currentlyAdded 选择平方半径、任一owned对象、<=；无真实Transport。 | 借双阈值 |
| [Mirage](Mirage.md)／狗子 | 阿福、彪子、旺财 | 历史Unity网络夹具（联合14/14） | 通过本项报告证据范围：NetworkProximityChecker严格<、认证连接、ForceHidden分支；采样次数更正。 | 借资格过滤；无滞回 |
| [UnityNetcodeEntities](UnityNetcodeEntities.md)／狗子 | 阿福、彪子、旺财 | 固定示例静态；版本阻塞 | 通过本项报告证据范围：UpdateConnectionPositionSystem 的 GhostImportance/距离分区与组件；7.2内部未验证。 | 借重要性与预算，不引DOTS |
| [CloudwuAoi](CloudwuAoi.md)／狗子 | 阿福、彪子、强子、旺财 | 历史Linux C 13/13；静态复核 | 通过本项报告证据范围：固定 aoi.c 的 mode 局部快照，双角色同时进入两移动组；三组合、热对、无Leave；单位修订。 | 借静动分离，不当完整可见集 |
| [Roost](Roost.md)／旺财 | 阿福、狗子、强子 | 仅 Go v1.12.6 公布 API | 通过本项报告证据范围：公开 BlockIndex/InterestManager/Cluster、旧新邻域、净Flush、cap近似，Leave契约；无内部原源码。 | 只借契约，不能推荐直接集成 |
| [KBEngine](KBEngine.md)／旺财 | 阿福、狗子、强子 | 固定 C++ 源码静态；谓词模型 | 通过本项报告证据范围：Witness 内进外离、多轴链触发；hasClient、压缩512限制和 pending 重入网络消息区别。 | 借双壳/事件驱动 |
| [LegendsOfHeroes](LegendsOfHeroes.md)／旺财 | 阿福、狗子、强子 | 固定 C# 源码静态；谓词模型 | 通过本项报告证据范围：AOIManager 同格早退、先更新格与通知、Leave/Enter差集交换，坐标向零截断风险。 | 借被动登记及差分 |
| [Luanti](Luanti.md)／旺财 | 阿福、狗子、强子 | 固定 C++ 源码静态；谓词模型 | 通过本项报告证据范围：getAdded/Removed 以真实数据和 known set 差分、玩家半径0不限；组包状态不代表送达。 | 借每观察者独立成员 |

本轮冻结版本共 61 条独立复核回执（Cloudwu 四人，其他每篇三人），加上阿飞20篇最终复核；五份独立记录：[阿福](Review-Afu.md)、[彪子](Review-Biaozi.md)、[狗子](Review-Gouzi.md)、[强子](Review-Qiangzi.md)、[旺财](Review-Wangcai.md)。Roost 的通过仅为 API 契约报告，不是实现级验收；NativeTrees 范围查询 partial 无源码，不能声称已查全。所有报告待 Lei 验收。

## 2. 我更推荐哪些思路

| 分层 | 推荐 | 为什么 |
|---|---|---|
| 动态逻辑实体粗筛 | 自研 Linear、复用紧凑数组 | 本次17,689实体动态负载维护成本最低；先不加复杂索引 |
| 静态对象粗筛 | XZ FixedGrid（待混合实测） | 静态0.131ms；只要低移动且查询局部，维护开销有可能占优 |
| 每观察者的显隐状态 | 独立三态 + 进入/离开双阈值（FishNet/KBEngine/GodotRust） | 防抖不是空间索引固有属性；同时保留旧集合差分与正确的实体生命周期 |
| 相机可见性 | 保守二维粗筛 + 真实有限3D视锥、Bounds精判，Vision作为旁路诊断 | 避免倾斜摄像机、高空FX或大实体漏查；Vision当前动态球未更新先修再测 |
| 预取、回位、预算 | Horizon的 desired/keep 思路 + 独立主/预览租约 | 不把多源资源并集当成每相机可见集合，也不把冷记录等同第二套渲染 |
| 特殊稀疏/高空场景 | 树族或复合索引作为后续试验 | 真正收益依赖移动率、密度、观察域数量、目标硬件；不能把静态点测试外推 |

## 3. 六算法真实数据复核

阿飞独立重算原始 CombinedSamples.csv 5400个唯一 (run, movers_percent, algorithm, tick)，每条 Core_ms = Index_update_ms + Query_ms + Mark_ms + Classify_ms，误差0；各静止或10%移动180帧，各100%移动540帧。单位ms，nearest-rank P95/P99。不是总帧耗，也不是原库全部系统性能。

| 算法 | 0% 平均 / P95 / P99 | 10% 平均 / P95 / P99 | 100% 平均 / P95 / P99 |
|---|---:|---:|---:|
| Linear | 0.623 / 0.658 / 0.672 | 0.618 / 0.658 / 0.695 | 0.623 / 0.660 / 0.702 |
| XZ FixedGrid | 0.131 / 0.145 / 0.179 | 1.692 / 1.763 / 1.813 | 1.745 / 1.846 / 1.892 |
| Mirror | 0.518 / 0.562 / 0.582 | 2.177 / 2.819 / 2.960 | 2.323 / 2.474 / 2.563 |
| Horizon WorldGrid adapter | 0.175 / 0.193 / 0.210 | 4.329 / 4.433 / 4.572 | 4.384 / 4.568 / 4.709 |
| UnityOctree | 0.150 / 0.168 / 0.185 | 3.404 / 5.533 / 5.896 | 15.270 / 17.265 / 22.115 |
| NetOctree | 0.209 / 0.235 / 0.243 | 3.681 / 5.779 / 5.972 | 17.166 / 19.287 / 23.342 |

源数据：[固定 Git 基线的原始CSV、报告与截图](https://github.com/BoyLei/AOITest-AI/tree/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Artifacts/MovingAoiBenchmark-20261221)。本次没有重跑 Unity；历史 30组候选/三态/租约 oracle 已通过，但本次未独立重新执行 oracle。GC数据包含 Editor/夹具，不能全部归因于库。Player/IL2CPP、多观察域真实性能、生成回收和完整相机接入仍待另测。

## 4. 重要纠错与未闭合缺口

- Cloudwu：原初稿把局部 mode 快照误解成对象 mode 的实时字段；实际两分支都读取缓存，双角色同时进入两个移动组。已由四位独立评审复核同版源码和修订稿。阈值单位改成世界坐标单位，不推断为米。
- GodotRust：原初稿把 AOI disabled 分支与正常 previous-current 移除混同。实际 disabled 时该移除数组为空，其他缓存与下发逻辑仍应单独分析；已修流程和伪代码。
- Linear：原图容易误解成状态不变就不刷新表现位置；实际 Publish 继续更新坐标，三态变化只控制颜色；已改。
- 其他纠正：Grid闭边界及epoch回绕、两种Octree类型图与查询对象、NativeTrees内部计数、Horizon provider、Nanoflann近支递归、Mirage采样次数、KBEngine hasClient、Luanti known发送顺序、Roost固定公开契约。详细证据见审阅记录。
- **保留缺口**：Vision动态球只有创建没有更新调用（静态确认、尚未实际动态运行确认）；NativeTrees和UnityNetcodeEntities未完成目标版本验证；Roost仅API；静态模型或Linux原生正确性不可替代Unity 性能数据。本轮只修文档，不改 Unity 源码、不提交 AOITest 项目。

## 5. 冻结版本指纹 SHA256（供核对）

| 报告文件 | SHA256 |
|---|---|
| 01-Linear.md | `fdc27796b6a4d739e4a3caeff2810d365417141636312fe030d020de691f2500` |
| 02-XZFixedGrid.md | `a52b5c3272efdb2ae815c8886c193b7b0e330e2d35419c7c155b211029d9479d` |
| 03-MirrorGrid2D.md | `afd0871841ee799570c9c3a94a41896d67e22eecbefbf13f3bfb0b72635ba9fe` |
| 04-SpaceHash2.md | `621c1bec98a7b7fcb599b37413ea4a323de113d27b7ff3bc06b46bf670293b89` |
| NetOctree.md | `2feaed8fcfb35d6093f128a4025bf85dc08e736db2b26a1264d8406289ade2f7` |
| UnityOctree.md | `68915997c46c54013e5665e6c6b8a780c0f48c32af58b184de695dfec816b5ad` |
| NativeTrees.md | `ddf079d6387d479322d89c9916c7c232f445dfbf89b430eb80228b760015ecb4` |
| OrthoTree.md | `bf0de29ed69197fd8cffc5a9357a299fd00bcc1ba592e6386e94aa8b4209c33a` |
| Nanoflann.md | `78c0271039ea60465cb0d484ac9efdb60761b433107bb9e0687b6a0796506b6d` |
| Horizon.md | `1d3a5070d649b28e33ca273f65cf4ccc9830aef1ddb5a2d75908bc9acc917d69` |
| Vision.md | `6758b97eea834287d18a2aec22f2334db7b2ccd2407c96705f7f738a0ab16614` |
| GodotRust.md | `63d9a9e4cb23068fcbdb958621d4c2e6a94a23c1c37e9c5f4222322a7ccdb5a9` |
| FishNet.md | `c4b5312fed85a1feb91fd32a214c1f5e64e0d618febec0d10475590597a5f65e` |
| Mirage.md | `4d73e76d4072a5113ae3f506b075b0fed18a71157e6426a7ad084e28c1e7aa56` |
| UnityNetcodeEntities.md | `a71e60d5517318f7a3a0847f41fcff1905c35fa3cfd7283287f69011afe5f002` |
| CloudwuAoi.md | `502f03a9b50dcf1f5c55803324d3179213c9428fde5de6dfd0cbd4f3f4ad938c` |
| Roost.md | `fe921974983052c1de559b2144e62133dccffa320f9131605ccf573fa0cd7b1e` |
| KBEngine.md | `fe31aa663919d71775c030d2c7cab2faed0d7cd819ee560d05375756305ea831` |
| LegendsOfHeroes.md | `d893eb5ebd67534b914ca673f4ffb2705ffdddacc52a00c64792cdc058c750e9` |
| Luanti.md | `7d367f41b016eb5e853198a5d9a6a361407d2942205a7c7fe31fa1e558a93b07` |
