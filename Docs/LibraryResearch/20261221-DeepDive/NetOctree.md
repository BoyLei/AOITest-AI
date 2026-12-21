# NetOctree 深度调研｜强子

**作者稿（最终验收状态见 FinalReview-Afei.md）。** 2026-12-21，AOITest 基线 879f3fd。本文区分上游原始点八叉树、AOITest 适配与未实现的产品设计。上游固定版本 [e07fc304](https://github.com/mcserep/NetOctree/tree/e07fc3049d6fc1498f042951483d394d0642ed5a)，BSD-2-Clause，项目留存 LICENSE。

## 1. 核心原理和适用范围

八叉树每层把三维正方体等分为八个子立方体。点根据与中心的 XYZ 比较确定唯一子节点，因此查询近距离实体时不用遍历整个地图。原库索引的是 **点与 T**，没有玩家/观察者、AOIState、模型实例、资源租约、相机视锥、滞回、帧回调。它不是三维 AABB 树；AOITest 把实体 Bounds 中心放树中，通过保守球查询和最终 AABB 相交判定确保边缘对象不漏。

## 2. 架构图：真实调用边界

```mermaid
flowchart LR
  A[AOITest EntityData 与 Bounds 快照] --> B["NetOctreeCandidate: Build / Update"]
  B --> C["Octree.PointOctree<int>"]
  C --> D["Node 递归八叉树"]
  O[观察者矩形候选区域 Bounds] --> Q["NetOctreeCandidate.Query"]
  Q --> C
  D --> E["GetNearbyNonAlloc: 候选 ID"]
  E --> F["原始 bodies[id].Intersects"]
  F --> G["候选 ID → 公共 Mark / Classify"]
  G --> H[Inside / Preview / Outside 与表现调度]
```

公共层不是原库职责。上游还提供射线邻近查询，本轮不使用。

## 3. 类图与实际数据布局

```mermaid
classDiagram
  class IAoiMovingCandidate {
    <<interface>>
    Build(Bounds[] input)
    Update(Bounds[] updated)
    Query(Bounds volume, List results)
  }
  class NetOctreeCandidate {
    -Bounds[] bodies
    -List~int~ coarse
    -PointOctree~int~ tree
    -float biggestBodyRadius
    +Build()
    +Update()
    +Query()
  }
  class PointOctree~T~ {
    -Node _rootNode
    -float _initialSize
    -float _minSize
    +int Count
    +Add(T obj, Vector3 pos)
    +Remove(T obj, Vector3 pos)
    +GetNearbyNonAlloc()
    -Grow()
    -Shrink()
  }
  class Node {
    +Vector3 Center
    +float SideLength
    -float _minSize
    -BoundingBox _bounds
    -List~OctreeObject~ _objects
    -Node[] _children
    -BoundingBox[] _childBounds
    -SubAdd()
    -SubRemove()
    -Split()
    -Merge()
    +GetNearby()
    +BestFitChild()
  }
  class OctreeObject {
    +T Obj
    +Vector3 Pos
  }
  class BoundingBox {
    <<struct>>
    +Size
    +Center
    +Contains()
    +Expand()
  }
  IAoiMovingCandidate <|.. NetOctreeCandidate
  NetOctreeCandidate --> PointOctree
  PointOctree *-- Node
  Node *-- Node : 0 or 8 children
  Node *-- OctreeObject
  Node --> BoundingBox
```

Node 是 PointOctree 的私有嵌套类，OctreeObject 则进一步嵌套于 Node，图中平铺便于理解。节点的 List 持有引用对象，插入会 new OctreeObject；每次 Split 会 new Node[8] 和八个节点；Merge 取消子数组（不是池化）。Node.SetValues 创建八个子包围盒。不要因 API 名为 NonAlloc 就误称动态更新零 GC。

## 4. 核心设计图：插入/动态更新/查询

```mermaid
flowchart TD
  A[Add ID 与坐标] --> B{根盒包含点}
  B -- 否 --> C[Grow: 根边长翻倍并挂旧根]
  C --> B
  B -- 是 --> D{已有子节点}
  D -- 是 --> E[BestFitChild 递归]
  D -- 否 --> F{当前小于8项 或半边长小于 minSize}
  F -- 是 --> G[分配记录加入 List]
  F -- 否 --> H[Split 八子节点]
  H --> I[迁移已有点至唯一子节点]
  I --> E
  E --> D
  J[Update 完整快照] --> K{中心变更}
  K -- 是 --> L[按旧坐标 Remove 并允许 Merge / Shrink]
  L --> A
  K -- 否 --> M[保留索引 仅复制 Bounds]
  Q[Query 矩形 Bounds] --> R[扩张球半径]
  R --> S{查询中心位于 Node 扩张盒内}
  S -- 否 --> T[剪掉子树]
  S -- 是 --> U[精确距离判断节点内点]
  U --> V[访问八子节点]
  V --> S
  U --> W[结果 ID 逐个 AABB 相交]
```

实际插入细节：根初始边长64、原点、最小节点边长4（适配器 L41）。原库 Add 外层不断 Grow，超过20次增长检查抛异常（L100-114）；Grow 根边长翻倍，中心向目标所在三轴方向平移旧半边长，保留非空旧根；Remove 有位置/无位置两重载，前者按 BestFitChild 单支下降，后者会查整树，项目用前者。叶节点阈值8，若第9点且允许进一步划分，分裂并重分配；最小尺度叶允许超过8点。BestFitChild：X>中心加1，Z>中心加2，Y<中心加4（等号固定走一边）；删除成功自底向上允许合并：只有全部孩子是叶且总记录≤8才可合并。根收缩只在单一八分体可容纳内容且不违反最小根尺度时发生（ShrinkIfPossible），每次 Remove 调用一次，不能理解为滞回防抖。

查询节点盒先按半径向各方向扩张，再判断查询中心是否在盒里，复原盒的原始大小。这个立方体剪枝保守，随后 Vector3.Distance ≤ r 检实际球；并行查询同树会碰共享可变盒，不作线程安全承诺。

## 5. 逐步例子

根边长64，中心(0,0,0)，先加入8个点，第9点触发分裂。例：ID17 从(8,1,-4) 到(8.1,1,-4)，子八分体未改变，AOITest 仍先 Remove(17,old)，再 Add(17,new)，所以它不是只在跨格时维护。即使实体视图未加载也可维护坐标。

观察盒中心(0,0,0)，extents=(10,1,10)，查询半对角线 sqrt(201)=14.18；最大实体 extents=(1,1,1) 时半对角线1.73，有效球半径≈15.91（实际另加浮点松弛项）。实体中心(10.5,0,0)，盒半径超过0.5，虽然实体中心不在查询盒，球仍候选且 AABB 相交能保留。中心(12,0,0) 且 extents=(1,1,1) 可能进入球，但最终 AABB 不相交，剔除。这是三角不等式保守粗筛，不把球查询误当精确 AABB。

适配器伪代码（依据真实代码，非原样复制）：

```text
Build: clone Bounds; scan all bounds for validity and max half-diagonal;
       index each center with its input array index;
Update: if count differs throw; if no tree rebuild;
        for each i: validate, check size, compare old center and new;
        if moved: Remove(i, old); Add(i,new)
        if removal fails or count mismatch rebuild;
        if insertion throws InvalidOperationException discard tree and copy snapshot;
        if size changed recompute max half-diagonal; copy full snapshot
Query: clear output; if invalid query or no tree use linear Bounds.Intersects;
       r = |volume.extents| + biggestBodyRadius
       r += 0.001 + 0.000002 * (IndexLimit+r)
       query.GetNearbyNonAlloc(center,r,coarse)
       foreach id in coarse: if bodies[id].Intersects(volume) add id
```

## 6. 成本及风险

深度 D 受根尺度及最小节点尺度限制，均匀分布且叶容量受控时单点查找近 O(D)，插入/带坐标删除通常 O(D+叶扫描/局部重分配)；根 Grow/Shrink、热点超8项叶、合并分裂有额外代价。未知坐标删除最坏遍历整树。球查询 O(访问节点数+测试对象数+输出数)，最坏 O(节点数+N)，没有 O(log N) 查询保证。适配动态每帧完整快照扫描和复制是 O(N)，中心移动 M 个另付 Remove/Add 成本；有尺寸变化需再扫描最大半径。一个巨型对象增大所有查询范围；浮点松弛在百万坐标限制下约2米固定量级，仍由最终 AABB 消除假阳性；NaN/Infinity 及超界 Bounds 走线扫或 Build 回退。Build Add 未捕获异常的路径需另外验证，不把异常保护泛化为所有入口都安全。当前固定长度索引不是生产 Slot+Generation。

## 7. 实测：AOITest 现有数据，不新跑 Unity

真实 Unity 2022.3.62f3c1 Editor / Apple M1 Pro，17,689 逻辑实体，统一圆形 AOI 10m/2m 与矩形候选，同一 GameObject 表现；30 帧预热/180 测量，100%三轮。核心=Index Update+Query+Mark+Classify；结果来自项目 PerformanceReport.md 和原始 CSV。

| 移动比 | N帧 | index avg ms | query avg ms | core mean / P95 / P99 ms | frame GC KiB |
|---|---:|---:|---:|---:|---:|
|0%|180|0.000|0.173|0.209 / 0.235 / 0.243|14.2|
|10%|180|3.493|0.153|3.681 / 5.779 / 5.972|292.0|
|100%|540|16.972|0.159|17.166 / 19.287 / 23.342|913.9|

与 Linear 100% core 0.623ms 比较：主要成本来自 **索引维护**，不是查询；帧级 GC 包含编辑器和测试夹具，不能据此准确归因库自身。0% 静态与 10/100% 动态租约路径不同，核心口径才公平。既有原始点查询 52 断言通过，统一集成动态 oracle 检查候选 ID/三态/租约已通过；不能证明线程安全、IL2CPP、真实视锥、多观察者或真正 loose AABB 树性能。无本轮复跑。

## 8. 对 Project3D 建议

首版不直接用该点树处理所有移动实体。它适于低移动、高度层分明或多个小范围观察者的待测候选；可借鉴递归剪枝和按旧坐标定向删除。若未来自研松散 AABB 索引，须区别节点宽松包围盒与表现滞回，真正 dirty slot 增量更新并独立测。AOI 视锥、方向预热、归位保温、双观察域及生命周期应在索引之外。

## 9. 可定位证据（AOITest commit 879f3fd）

- `Assets/AOITest/TestNetOctree/NetOctreeCandidate.cs` L10–57 Build/注册；L63–144 动态更新/回退；L146–190 查询与有效范围。
- `Assets/AOITest/TestNetOctree/Vendor/Octree/PointOctree.cs` L31–90 字段/构造；L100–153 Add/Remove；L162–222 query；L231–278 Grow/Shrink。
- `Assets/AOITest/TestNetOctree/Vendor/Octree/PointOctreeNode.cs` L21–92 结构；L139–201 Add/Remove；L249–279 点查询；L324–396 Shrink/BestFitChild；L437–617 SetValues、分裂、合并。
- `Assets/AOITest/TestNetOctree/Vendor/Octree/Data/BoundingBox.cs` L22–45 结构；L114–144 Expand/Contains。
- `Artifacts/MovingAoiBenchmark-20261221/PerformanceReport.md` 及 CombinedSamples.csv、Run1-AllMoving/、Run2-RepeatAll/、Run3-Extended/；`Assets/AOITest/TestNetOctree/README.md` 原始版本及测试范围。
