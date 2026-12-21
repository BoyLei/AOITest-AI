# 狗子独立复核记录｜2026-12-21

范围：AOITest HEAD 879f3fd12bb7c7b9074576b77b3afa54bb4316eb；彪子4篇、强子5篇、旺财4篇。未复核本人4篇，不代替其他两位评审或阿飞终审。不重新运行 Unity、Go 或 C++。本轮为实际源码/历史测试/图意一致性复核（Mermaid 静态阅读，未独立运行渲染器）。API-only 和历史模型不能升级成原库实测。下述通过只针对本轮实际阅读的版本与证据范围。

| 报告 | 结论 | 核心复核及建议 |
|---|---|---|
| 01-Linear | 通过 | AoiRegistry.cs 59–93、SelectedAoi.cs 69–169、EntityData.cs 50–135 与 AoiDemo.cs 458–555 支持连续全扫、AABB 接触、候选与三态分离、无索引维护。三图原理一致。流程图的状态变化不要误解为位置呈现只在三态变化时更新，正文已区分。 |
| 02-XZFixedGrid | 通过 | AoiRegistry.cs 98–228 的索引插入、交换、旧/新边界比较及查询范围与图文一致；外扩边界候选与精判不是同一层。建议流程图补循环出口，文字“比较八个格地址”明确四对边界共八个地址。 |
| 03-MirrorGrid2D | 通过 | MirrorGridCandidate.cs 11–134 与 Vendor/Grid2D.cs 10–102：网格九邻、宽范围回退、候选去重与外部 AABB 精判一致。没有把 CPU 结果外推为 Mirror 全网络性能。 |
| 04-SpaceHash2 | 通过（静态原库） | 本地 Reference/TestSpaceHash2/Upstream/src/hash2.cs：截断夹紧、格查询、边界包含、自忽略 d²<1e-4、GetOne 等距覆盖、比较器等值行为均有源码支持；无单对象 Update/Remove 和 Unity 排名。保留许可与 native 旧证据边界。 |
| NetOctree | 通过＋小修建议 | PointOctreeNode.cs、BoundingBox.cs 与 NetOctreeCandidate.cs 证实点树、近邻盒扩张恢复、移动 Remove/Add、树边界与层级回落。图中 OctreeObject 的所有者应精确写成 Node 的嵌套记录，不是 PointOctree 的直接私有嵌套。 |
| UnityOctree | 通过 | PointOctreeNode、UnityOctreeCandidate 证实点树、Remove/Add、合并和扩张、查询非分配版本；原库 API 与适配精判区分。移动成本来自既有 Unity CSV。 |
| NativeTrees | 通过（静态节选） | 实际 NativeParallelHashMap<uint,int>、octant mask、分裂阈值和稀疏子节点与图文一致；没有把本地仅有的源码节选推断为已验证完整 query/Unity job。 |
| OrthoTree | 通过（静态与历史 Linux） | 固定上游 orthotree.h blob f47846e90d22f82326e7191a121231de2bd5abe4，L14116–14137 动态/静态别名；L9903–10052 退化范围、根覆盖 iota/存储分支、DFS 与 tester。图文与夹具严格球过滤一致，非原库防抖，不参与 Unity 排名。 |
| Nanoflann | 通过（静态与历史 Linux） | 固定 nanoflann.hpp blob 8a94aa1d7d1005eeada12efee8e45e2d3234b766 L1955–2026：叶严格比较、child2 相对偏移、近支/远支下界、恢复 dists。图文正确；流程图建议明确近支递归已完成后判远支。 |
| Roost | 通过（仅 API） | pkg.go.dev 页面 L355–426、468–636 实际公开声明核对：格候选、版本、房间镜像、净事件和 room→band、容量近似、并发约束均支持。固定版本 URL 独立重取失败但无版本 URL 公开页可读；原实现未取得，三图仅契约。单阈值序列5次、双阈值3次数学复算一致。 |
| KBEngine | 通过（静态） | 固定 witness.cpp blob bd3bf40151a3f08f8479144bcb28be773c3897e4 L277–471、view_trigger.cpp L15–52：内进外出、512限制、pending 重新进入可能立即发送 LeaveWorld，图文正确。建议将“没有 client script module”准确写为 pScriptModule()->hasClient() 为 false（不是指针不存在）；历史 V8 谓词模型不是原库运行。 |
| LegendsOfHeroes | 通过（静态） | 固定 AOIHelper.cs blob 14744f3dd076bbaf5e4802120e4d940683237d41 L7–43；AOIManagerComponentSystem.cs blob bbf6cd76059f742c8e58d3af0cbfd1bd7c061f97 L7–180。格坐标截断、Player leaveR+1、先 Leave 集差后 Enter 集差、交换集合、旧/新订阅通知一致。历史 V8 模型非实际 ET。 |
| Luanti | 通过（静态） | 固定 server.cpp blob 4d6e8499b12c7325db94992f5d5020e98d2e39f2 L2244–2320；serverenvironment.cpp L1226–1298、activeobjectmgr.cpp L158–201：当前 known 集合 Remove 与全体 Add 两路、距离和玩家无限半径、观察权限与网络差分一致。历史7次谓词翻转非引擎实测。 |

## 独立数字核算
直接读历史 CombinedSamples.csv，按算法/移动比例分组重算 Core 均值、nearest-rank P95/P99，不读取作者表数值作为输入。180/180/540帧分母。下列单位 ms，依次为0%、10%、100%移动率；五组报告中引用的数字匹配。

|算法|0% mean/p95/p99|10% mean/p95/p99|100% mean/p95/p99|
|---|---|---|---|
|Linear|.623/.658/.672|.618/.658/.695|.623/.660/.702|
|XZ fixed grid|.131/.145/.179|1.692/1.763/1.813|1.745/1.846/1.892|
|Mirror|.518/.562/.582|2.177/2.819/2.960|2.323/2.474/2.563|
|NetOctree|.209/.235/.243|3.681/5.779/5.972|17.166/19.287/23.342|
|UnityOctree|.150/.168/.185|3.404/5.533/5.896|15.270/17.265/22.115|

OrthoTree/nanoflann 旧夹具 Reference/TestNanoflann/compare.cpp.txt 的断言计数 150×2×103×3+150=92,850，每算法独立；点集合静止，观察者移动；130→2的滞回为夹具策略。原库并无同证据下的 Unity 耗时。

## 本轮评审文件 SHA-256
181ee017ac15523166edb7e886e1feb52aeafc4d93768d82871934da7584f82f  01-Linear.md
873e319054a0312d3221fdac5f1947c2ad7f3e8ddd3036d1f8ca1675e900c77c  02-XZFixedGrid.md
de0809d5f85c26c12ac5113120d30d17f03662d5a169db2e878963e46f5b188c  03-MirrorGrid2D.md
4ab6bc884fae973be80c1f09da3cc0708c9cc1aa6642191f064b2b4b8c369b54  04-SpaceHash2.md
d4962dbc3f45d4e2eba1e4b0c6f9963aa9a8ef63d77e09e60992388ee99bb24c  NetOctree.md
66359eacedf730cd685dd218e6a483f00a550c66d8c93ecb1839b694ae2828bf  UnityOctree.md
ac610a6f3b19845fafc40cef530550fce7ee39ac70a2a6e1321b90b7e8c9212b  NativeTrees.md
4dd442232f0631430d2d771f5a65ce70b4660e05936580306f8e0f7ec7a97a1c  OrthoTree.md
970136ce1ebd32b019e59ba2f3cc0ecf7e4ae0909a212b9730a1d2cc02a298be  Nanoflann.md
e4bdcc650d899fe591c6295c99178015704abd6b0ccb7cda81b91caca1cf96b4  Roost.md
0617829609ed23707ce95f6368eb897242cabaa8d68a7cc82ab2075b455bbc3b  KBEngine.md
78a2c0c6b9ee475775055637d6d98f2d112eb94c74b214bfa68c419e7559c4e8  LegendsOfHeroes.md
5018d33ebe72478a67fbbfcb7089d4cc49fe56a97003dd51e3c9a3c2fe3879d7  Luanti.md

## 复审修订回读
- 彪子最终四篇：统一状态头；Grid 的四组边界八个坐标、比较四对已修，流程及源码说明再查无新增阻断。复审通过。
fdc27796b6a4d739e4a3caeff2810d365417141636312fe030d020de691f2500  01-Linear.md
a52b5c3272efdb2ae815c8886c193b7b0e330e2d35419c7c155b211029d9479d  02-XZFixedGrid.md
afd0871841ee799570c9c3a94a41896d67e22eecbefbf13f3bfb0b72635ba9fe  03-MirrorGrid2D.md
621c1bec98a7b7fcb599b37413ea4a323de113d27b7ff3bc06b46bf670293b89  04-SpaceHash2.md
- 旺财最终四篇：统一作者稿状态头；KBEngine hasClient() 判定准确区分模块指针/客户端脚本，三份其他报告的证据边界及核心图意未变。复审通过。
fe921974983052c1de559b2144e62133dccffa320f9131605ccf573fa0cd7b1e  Roost.md
fe31aa663919d71775c030d2c7cab2faed0d7cd819ee560d05375756305ea831  KBEngine.md
d893eb5ebd67534b914ca673f4ffb2705ffdddacc52a00c64792cdc058c750e9  LegendsOfHeroes.md
7d367f41b016eb5e853198a5d9a6a361407d2942205a7c7fe31fa1e558a93b07  Luanti.md
- 强子最终五篇：作者稿状态头统一，NetOctree 明确双层嵌套，Nanoflann 近侧递归与远侧剪枝顺序正确，NativeTrees 公开节选边界保留，UnityOctree/OrthoTree 核心和历史测试口径一致。复审通过。
2feaed8fcfb35d6093f128a4025bf85dc08e736db2b26a1264d8406289ade2f7  NetOctree.md
68915997c46c54013e5665e6c6b8a780c0f48c32af58b184de695dfec816b5ad  UnityOctree.md
ddf079d6387d479322d89c9916c7c232f445dfbf89b430eb80228b760015ecb4  NativeTrees.md
bf0de29ed69197fd8cffc5a9357a299fd00bcc1ba592e6386e94aa8b4209c33a  OrthoTree.md
78c0271039ea60465cb0d484ac9efdb60761b433107bb9e0687b6a0796506b6d  Nanoflann.md
- Roost/Luanti 冻结版补检：Roost 已指向固定 Go 模块版本路径；公开 API L562、L625、L631 支持 Leave Band=-1 和注销双方触发相应 Leave。Luanti 固定 server.cpp L2244–2320 证明本地 known/count 在 Send(&pkt) 调用前更新，不是远端确认；送达不是该集合的保证。两个冻结 SHA 与前面终版签字一致，复审通过。
