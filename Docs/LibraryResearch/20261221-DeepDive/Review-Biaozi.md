# AOI 深度调研独立审阅｜彪子

审阅基准：AOITest HEAD 879f3fd12bb7c7b9074576b77b3afa54bb4316eb；2026-12-21 22:14（UTC+8）。
独立逐篇对照源码、夹具、既有结果和图表，不复审本人四稿。以下判定仅为一位审阅者的结论，不代表三人互审或阿飞终审。未重新执行 Unity/C++/Rust；性能核对是报告与既有证据相互印证，非本轮实测或生产环境保证。每篇三张或以上 Mermaid 源图已核对图意，未逐图执行渲染。

| 文件 | 独立核对证据与结论 | 初审 |
|---|---|---|
| NetOctree | 本地 TestNetOctree/Vendor/Octree/PointOctreeNode.cs L21、82、249–279；PointOctree.cs Grow L100–114；点树候选盒扩张、精确 Vector3.Distance、Remove/Add、扩根上限与回退、52点断言、三组动态benchmark统计一致。建议把 OctreeObject 写成 Node 的直接私有嵌套类（PointOctree 的间接嵌套），流程扩张盒内判断的对象是查询中心。 | 核心通过，补注待回读 |
| UnityOctree | 本地 TestUnityOctree/Vendor/PointOctreeNode.cs L155–188；现代分支 ClosestPoint 平方距离判盒、逐点平方距离；更新 Remove/Add，无异常回退；52点断言及三组动态统计吻合。架构/类/流程三图区分 Adapter 和上游。 | 通过 |
| NativeTrees | Reference/TestNativeTrees/Upstream 固定 NativeOctree.cs.txt L14–342：Morton 风格路径位、根1、子8选、深度范围、超过容量才分裂并复分配、离散节点表，未发现一般动态移除/更新。建议图文补内部节点超容量 count 仅作分裂标记而非子树总数；L86 objectsPerNode=0未校验除数为静态风险（未经运行）。仅源证据。 | 核心通过，补注待回读 |
| OrthoTree | 固定 commit 03046e2… 的 blob f47846e90d22f82326e7191a121231de2bd5abe4 上游单头文件源码（以报告准确路径为准）L13181–13203、8362–8452、9903–10052、14116–14137、14413–14444、13622–13694：结构、半径查询以 RangeSearch/精确几何夹具组合、树与容器更新回滚差异。Reference/TestNanoflann/compare.cpp.txt L13–64 的 103点、150帧、两观察者及 92,850 计数、130→2 边界翻转吻合，非 Unity、无动态实测。 | 通过 |
| Nanoflann | 固定 4e832c0842f2de9072a00736d542741e578cfc7c include/nanoflann.hpp L1746–2026、2180–2586：连续 preorder 数组、child2 相对偏移、左邻右偏移、分割轴选择/夹紧/近半分区、远侧下界剪枝、严格 d²<r²；静态树数据引用与夹具证据同 OrthoTree，动态类型未测。 | 通过 |
| Horizon | TestHorizon/Vendor/WorldGrid.cs L6–72、HorizonGridCandidate.cs L14–206 及隔离工程 O2.Horizon Runtime/StreamSetSolver.cs L8–58：8m格、1024上限、边界裕量/回退、状态快照差分；上游 critical/desired/keep、velocity>1预测，21/21历史夹具、三档动态数据吻合。StreamInterfaces.cs L7–37 的 ICellRequestProvider.IsActive 建议补入类型图。 | 核心通过，补注待回读 |
| Vision | Packages/com.mackysoft.vision/Runtime/CullingGroupProxy.cs L29–63、137–187、211–300、308–349；TestVision/VisionCullingDiagnostic.cs L18–174；AoiDemo.UI.cs 中球阵列通常只构建一次，UpdateSubjects仅定义无生产调用：移动后 Sphere 数据滞后属于真实静态风险。独立 Camera、Vision 非空间索引、历史 Metal 结果及不计六算法排名均吻合。 | 通过 |
| GodotRust | 固定 1e2607e79742ba09fe50bcb010a81521458ea6bb rust/server/src/net/broadcast.rs L65–265、267–765、790–983：2D格每tick全建，认证peer、进出阈值、自身保底、旧新bitset、旧集合差分、基线等精确ACK、pin移除与自身、变化mask提交逻辑。网络LOD不同于视觉三区，服务器同步选择不能等于客户端已收到。明确未运行、未集成。 | 通过 |
| FishNet | TestFishNet/Editor/Vendor/DistanceCondition.cs L14–104：平方距离≤、currentlyAdded进入/退出阈值、按时更新、setter百分比不作负数校验；历史14/14为网络库组合夹具，并非联网或客户端渲染性能。三图正确区分库接口与夹具。 | 通过 |
| Mirage | 本地 TestMirage/Editor/Vendor/NetworkProximityChecker.cs L22–100：严格<、认证玩家/HasCharacter过滤，ForceHidden优先，无代码层滞回/强制owner豁免；5翻转夹具和历史范围吻合。 | 通过 |
| UnityNetcodeEntities | Reference 中 UpdateConnectionPositionSystem.cs.txt L9–74 创建 GhostDistanceImportance、GhostImportance 函数指针/分块共享字段配置，关闭销毁 singleton 并恢复标记，未移除 GhostConnectionPosition；示例固定位置不代表相机AOI。无运行证据，不外推。 | 通过 |
| CloudwuAoi | 固定 54660b509d6f91bba24d0307c565a5f355508812 aoi.c L332–382、393–420、439–455、458–503；5移动阈值、10 Near、20距离界/热对、引用及三组匹配基本正确。但 L439 缓存 int mode=obj->mode；L440–455 watcher/marker均检查局部 mode。清 obj->mode 不会改变局部 mode，wm对象可以同时进入移动 watcher 与移动 marker。原报告 L106 声称同轮落移动watcher/静态marker导致潜在漏报不成立，必须删改；其他已核对证据不受影响。 | 待修正复核 |

## 审阅初稿指纹（SHA256）

~~~text
d4962dbc3f45d4e2eba1e4b0c6f9963aa9a8ef63d77e09e60992388ee99bb24c  NetOctree.md
66359eacedf730cd685dd218e6a483f00a550c66d8c93ecb1839b694ae2828bf  UnityOctree.md
ac610a6f3b19845fafc40cef530550fce7ee39ac70a2a6e1321b90b7e8c9212b  NativeTrees.md
4dd442232f0631430d2d771f5a65ce70b4660e05936580306f8e0f7ec7a97a1c  OrthoTree.md
970136ce1ebd32b019e59ba2f3cc0ecf7e4ae0909a212b9730a1d2cc02a298be  Nanoflann.md
200d8f3441934e43d9da5e45a6fd452cbe612fa691b4eac3f6ae5e7931ffd8c6  Horizon.md
e8426936a349aa72f92025a513d31071237a5309ba28f83757d54714a2b33bc1  Vision.md
53819668a0bb8eda1f351777370762de763e11902676ce297b9b3e747704dd7f  GodotRust.md
8e437d99f24e69a6aa4127fe1f95ccda6ffa122ccaf75e28d006f1b74756e265  FishNet.md
908f094e0f6b208a0ca5bcd41b9a2d6ac6112001d55faa7b63acf27fd18cd6b3  Mirage.md
cc871c1cd560cd4ac4eb72618075c294818d36cc5595c7f7c965c9eaddf094fd  UnityNetcodeEntities.md
18d34491267ffe6d0d7e70d7f82fb5bdd1752197c2d7056d7053bddbb4896c7a  CloudwuAoi.md
~~~

## 作者修订复核

已复查 CloudwuAoi 固定物理行 L439–455，正文、三组配对流程与伪代码将双角色按局部 mode 快照同时归入两组，纠正原误判；距离单位改为世界坐标单位。其余风险及未运行声明保留，复核通过。Mirage 七次采样、五次切换序列正确；FishNet 和 UnityNetcodeEntities 状态头更新不改变内容。Horizon 类型图补 ICellRequestProvider.IsActive；Vision 仍标识动态 sphere 未同步；GodotRust 更新候选格数边界、缓存和 ACK说明，代码边界明确；三篇复核通过。NetOctree 已准确注明嵌套关系及查询中心，NativeTrees 已注明内部超容量计数标志与零容量未校验，核心补注复核通过。

作者确认终版后记录 SHA；以下各条仅本次独立复核通过，不代替其余审阅人。
~~~text
1d3a5070d649b28e33ca273f65cf4ccc9830aef1ddb5a2d75908bc9acc917d69  Horizon.md
6758b97eea834287d18a2aec22f2334db7b2ccd2407c96705f7f738a0ab16614  Vision.md
63d9a9e4cb23068fcbdb958621d4c2e6a94a23c1c37e9c5f4222322a7ccdb5a9  GodotRust.md
c4b5312fed85a1feb91fd32a214c1f5e64e0d618febec0d10475590597a5f65e  FishNet.md
4d73e76d4072a5113ae3f506b075b0fed18a71157e6426a7ad084e28c1e7aa56  Mirage.md
a71e60d5517318f7a3a0847f41fcff1905c35fa3cfd7283287f69011afe5f002  UnityNetcodeEntities.md
502f03a9b50dcf1f5c55803324d3179213c9428fde5de6dfd0cbd4f3f4ad938c  CloudwuAoi.md
2feaed8fcfb35d6093f128a4025bf85dc08e736db2b26a1264d8406289ade2f7  NetOctree.md
68915997c46c54013e5665e6c6b8a780c0f48c32af58b184de695dfec816b5ad  UnityOctree.md
ddf079d6387d479322d89c9916c7c232f445dfbf89b430eb80228b760015ecb4  NativeTrees.md
bf0de29ed69197fd8cffc5a9357a299fd00bcc1ba592e6386e94aa8b4209c33a  OrthoTree.md
78c0271039ea60465cb0d484ac9efdb60761b433107bb9e0687b6a0796506b6d  Nanoflann.md
~~~
