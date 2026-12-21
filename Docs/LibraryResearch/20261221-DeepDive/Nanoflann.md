# nanoflann 深度调研｜强子

**作者稿（最终验收状态见 FinalReview-Afei.md）。** 2026-12-21 / AOITest 879f3fd。上游 BSD-2-Clause，[4e832c08](https://github.com/jlblancoc/nanoflann/tree/4e832c0842f2de9072a00736d542741e578cfc7c)；GitHub 内容接口成功取到固定 `include/nanoflann.hpp`（5665源码行，Git blob 8a94aa1d7d1005eeada12efee8e45e2d3234b766）。项目只保存测试夹具和报告，未将原库源码或二进制导入 Unity。

## 1. 架构图：KD-tree 不是八叉树

```mermaid
flowchart LR
  A["Points.p: vector<array<double,3>>"] --> B[DatasetAdaptor API]
  B --> C[KDTreeSingleIndexAdaptor]
  C --> D[KDTreeBaseClass]
  D --> E["vAcc_: 数据集点ID"]
  D --> F["nodes_: 深度优先连续 NodeArray"]
  D --> M[构建: 按单轴切分]
  Q[观察者坐标 / r²] --> C
  C --> R[RadiusResultSet]
  C --> F
  F --> L[L2_Simple_Adaptor 精确平方距离]
  B --> L
  L --> R
  R --> H[ResultItem ID 和距离]
  H --> S[夹具独立观察域状态]
```

KD-tree 每层选一个分割轴和分割值，再把点集二分为左右子树；它不是 3D 八分体，也不是规则网格。特别适合静点云的半径和近邻查询。这里使用的是 `KDTreeSingleIndexAdaptor<Metric,Points,3,size_t>` 静态索引；其他 dynamic/incremental 类型存在，但不属于已经实测路径。

## 2. 类型图：数据和索引分离

```mermaid
classDiagram
  class Points {
    +vector p
    +kdtree_get_point_count()
    +kdtree_get_pt(index,dimension)
    +kdtree_get_bbox()
  }
  class KDTreeSingleIndexAdaptor {
    -DatasetAdaptor dataset_
    -KDTreeSingleIndexAdaptorParams indexParams
    -Distance distance_
    +buildIndex()
    +radiusSearch()
    +radiusSearchCustomCallback()
    +findNeighbors()
  }
  class KDTreeBaseClass {
    -vector vAcc_
    -NodeArray nodes_
    -BoundingBox root_bbox_
    -Size leaf_max_size_
    -makeNode()
    -divideTree()
    -middleSplit_()
    -searchLevel()
  }
  class Node {
    +NodeIndex child2
    +leaf left / right
    +nonleaf divfeat / divlow / divhigh
    +isLeaf()
  }
  class L2_Simple_Adaptor {
    -DataSource data_source
    +evalMetric()
    +accum_dist()
  }
  class RadiusResultSet {
    +DistanceType radius
    +vector m_indices_dists
    +addPoint()
    +worstDist()
    +sort()
  }
  class KDTreeSingleIndexAdaptorParams {
    +leaf_max_size
    +n_thread_build
  }
  KDTreeBaseClass <|-- KDTreeSingleIndexAdaptor
  KDTreeSingleIndexAdaptor --> Points : const dataset ref
  KDTreeSingleIndexAdaptor --> L2_Simple_Adaptor
  KDTreeSingleIndexAdaptor --> KDTreeSingleIndexAdaptorParams
  KDTreeBaseClass *-- Node : contiguous vector
  L2_Simple_Adaptor --> Points
  KDTreeSingleIndexAdaptor ..> RadiusResultSet
```

图里 Points 是 AOITest 夹具自定义数据适配器，其余来自固定上游。上游 Base 是 CRTP；Node 使用 union 共享叶区间/非叶分割字段，`child2==0` 表示叶；否则左孩子为数组下一项、右孩子是相对偏移。节点是 contiguous preorder 数组，避免逐个节点独立指针分配；叶保存 vAcc_ 的索引区间 [left,right)，不是复制坐标。索引的 dataset_ 是 const reference，外部数据寿命必须覆盖索引；修改坐标并不能自动更新树空间分区。

## 3. 核心算法图：建树与半径查询

```mermaid
flowchart TD
  A[buildIndex: 读点数、初始化 vAcc_] --> B[保留 nodes_ 容量后 clear]
  B --> C[计算根 BoundingBox]
  C --> D{当前区间点数 <= leaf_max_size}
  D -- 是 --> E[保存 leaf 索引区间与点盒]
  D -- 否 --> F[选最长跨度附近且实际 spread 最大的轴]
  F --> G[取盒中点并夹紧到实际数据范围]
  G --> H[planeSplit: 按小于/等于/大于切值重排ID]
  H --> I[选择较平衡切分位置]
  I --> J[递归建左右子树 扁平存储]
  J --> D
  Q[radiusSearch: 输入 c 与 r²] --> R[RadiusResultSet 清空结果]
  R --> S{叶子}
  S -- 是 --> T[按 vAcc_ 读取点 严格 d²<r²]
  T --> U[加入 ID 和平方距离]
  S -- 否 --> V[按分割轴递归完整搜索近侧子树]
  V --> W[更新远侧距离下界]
  W --> X{下界满足搜索阈值}
  X -- 是 --> S
  X -- 否 --> Y[远子树剪枝]
```

实际路径：buildIndex 更新点数、初始化 vAcc_、clear nodes_ 保留容量，非空进入 buildTree；makeNode 若叶容量≤参数则直接存区间并计算实际点盒，否则 middleSplit_ 先求盒各轴的最大跨度，再对接近最大跨度的轴计算实际 spread 选最大者；取盒中点并夹紧到点数据 min/max，planeSplit 形成小于/等于/大于的段，挑接近一半的可用切分索引。divideTree 先构左后右，右子偏移计算，finalizeSplitNode 记录左边最高、右边最低坐标和子盒并集。这不是每层机械轮切 x/y/z，也不是必须严格排序中位点。

搜索 leaf 原码 L1955–2026：精确距离在 L2_Simple_Adaptor.evalMetric 遍历维度求 diff² 和；内部节点比较分割轴和 divlow/divhigh，先近侧，远侧通过原先各轴的 distance 下界替换得到新 mindist；默认精确搜索 eps=0，下界<=worstDist 才进入另一支。最后恢复该轴 dists。RadiusResultSet.addPoint 规定 dist<radius（排除恰贴边界），worstDist 始终是半径参数；radiusSearch 对 L2 参数定义为平方半径，默认可排序结果（排序参数在 SearchParameters）。输出可复用调用方 vector，但夹具每次新建 vector，不能宣称全流程无分配。

### 例：为什么 KD-tree 不必全扫

分割轴 X，左侧点 x≤3、右侧点 x≥7；观察者 x=0、半径5（传 r²=25）。近侧左先查，右支最近 x=7 的坐标差下界49>25，剪掉整个右支。若观察者 x=4，右侧下界9≤25，则继续访问而不是认定右边全可见；还需 y/z 精确距离。点(3,4,0)到原点 d²=25，严格边界不纳入。示例仅展示概念，不替代实际分割轴数据。

```text
dataset = Points(p)
tree = KDTreeSingleIndexAdaptor(L2_Simple_Adaptor, dimension=3,
                               dataset, leaf_max_size=10)
Query(c,r):
  result = vector<ResultItem>()
  tree.radiusSearch(c, r*r, result)
  got = Bitset(dataset.count)
  for item in result: got[item.first] = true
  return got
each observer: state = previous ? Query(c,110) : Query(c,100)
```

不会自动进行实体尺寸扩展/AABB相交、视锥、加载或归位策略。对普通静态 adaptor，若坐标发生变化，需要 rebuild 保证索引与数据一致；本固定头文件还存在 `KDTreeSingleIndexDynamicAdaptor`、`KDTreeSingleIndexIncrementalAdaptor`，本测试**未执行这些类型**，不将其增删接口或效率外推为已验证。

## 4. 复杂度和历史证据

构建通常随节点点集扫描及分区，在近似平衡时 O(N log N)（固定维度），节点深度约 log(N/叶容量)，数据分布影响偏斜；查询 O(访问节点+精确检查点数+结果)，最坏遍历整个树；如果默认结果排序还要 O(k log k)。数据点索引 O(N)，节点 O(N)，不是承诺每次必定 O(log N) 或更快。

历史 Linux x86-64/G++14.2 的固定 103 点、150 帧、两个观察者，92,850 条计数内的检查通过。每帧2×103×3=618条入/出/历史状态检查，另1条主查询前后不变，150×619=92,850；独立最终边界断言 130次→2次。两个观察者共享同树但各自历史位数组，防抖由 **测试夹具** 负责。没有 Unity/DLL 互操作或 Player/IL2CPP 没有帧 CPU/GC 测量，点数据没有移动；本轮未重跑。不能和六个 Unity 算法 benchmark 排名直接比较。

建议：静态点和最近邻是很好参考，尤其扁平节点数组、平方距离以及较近分支优先，不过 Project3D 当前首版需要动态实体三态、真实 Bounds/视锥与资源租约，不宜直接引 native 库。需目标设备上测跨语言调用开销、写入重建/增量适配、GC/native分配、实际移动与多观察者。

## 5. 可定位源码证据

- [固定 nanoflann.hpp](https://github.com/jlblancoc/nanoflann/blob/4e832c0842f2de9072a00736d542741e578cfc7c/include/nanoflann.hpp#L1746)：L545–603 RadiusResultSet；L864–892 L2；L1746–1858 数据结构；L1955–2026 searchLevel；L2180–2272 构建递归；L2485–2586 分割；L2918–3039 静态 adaptor/Build；L3183–3204 半径查询；L3563、3842 动态与增量类型存在，未实测。
- 本地 `Reference/TestNanoflann/compare.cpp.txt` L13–19 dataset与平方距离，L33–40 KDTree query，L42–64 两观察者状态与验证；`Reference/TestNanoflann/README.md` 历史 Linux 环境和复现命令。
