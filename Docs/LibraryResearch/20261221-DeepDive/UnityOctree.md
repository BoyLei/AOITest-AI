# UnityOctree 深度调研｜强子

**作者稿（最终验收状态见 FinalReview-Afei.md）。** 2026-12-21，AOITest 基线 879f3fd；原库固定 [bbc47357](https://github.com/Nition/UnityOctree/tree/bbc473571c8a0879024077a928ca658a52ecbd99)，BSD-2-Clause。项目仅引入 PointOctree 两份源码；原库另有 BoundsOctree，未纳入统一测试，不能把点树表现外推到松散 AABB 树。

## 1. 架构与核心

```mermaid
flowchart LR
  D[EntityData / Bounds snapshot] --> A[UnityOctreeCandidate]
  A --> T["PointOctree<int>"]
  T --> N["PointOctreeNode<int>"]
  N --> N
  Q[观察者候选矩形] --> A
  A --> S[原生球形候选]
  S --> B[真实 Bounds.Intersects 过滤]
  B --> H[公共 AOI 三态判定 / 资源租约]
```

树将 3D 空间递归八分。原 API Add/Remove/GetNearby 可以动态增删 **点**，不管理相机、表现层、玩家归属及边界滞回。适配器负责把输入数组下标 ID 对应到 Bounds 中心，原生查询回 ID 后再精判。

## 2. 类图

```mermaid
classDiagram
  class IAoiMovingCandidate {
    <<interface>>
    Build()
    Update()
    Query()
  }
  class UnityOctreeCandidate {
    -Bounds[] bodies
    -List~int~ coarse
    -PointOctree~int~ tree
    -float biggestBodyRadius
    +Build(Bounds[] input)
    +Update(Bounds[] updated)
    +Query(Bounds volume, List results)
  }
  class PointOctree~T~ {
    -PointOctreeNode~T~ rootNode
    -float initialSize
    -float minSize
    +int Count
    +Add()
    +Remove()
    +GetNearbyNonAlloc()
    +DrawAllBounds()
    +DrawAllObjects()
    -Grow()
    -Shrink()
  }
  class PointOctreeNode~T~ {
    +Vector3 Center
    +float SideLength
    -Bounds bounds
    -List~OctreeObject~ objects
    -PointOctreeNode~T~[] children
    -Bounds[] childBounds
    -float minSize
    +BestFitChild()
    +GetNearby()
    -SubAdd()
    -SubRemove()
    -Split()
    -Merge()
    -ShouldMerge()
  }
  class OctreeObject {
    +T Obj
    +Vector3 Pos
  }
  IAoiMovingCandidate <|.. UnityOctreeCandidate
  UnityOctreeCandidate --> PointOctree
  PointOctree *-- PointOctreeNode
  PointOctreeNode *-- PointOctreeNode : 0 or 8
  PointOctreeNode *-- OctreeObject
```

Unity 的 Vector3、Bounds 为值类型；每个记录 OctreeObject 是 class；每次新增对象的 new、Split 的8子节点和数组、Merge 丢弃子节点均非池化。这个版本 Node 为独立 public 类（NetOctree 为私有嵌套 Node），公开 Gizmos 调试绘制接口，不代表运行时在绘制胶囊。

## 3. 原始设计：更新与查询的区别

```mermaid
flowchart TD
  A[Add 点] --> B{根包含点}
  B -- 否 --> C[Grow 边长翻倍 重用旧根]
  C --> B
  B -- 是 --> D{已有子节点}
  D -- 是 --> E[按 XYZ 唯一子节点递归]
  D -- 否 --> F{8项未满 或不能再划分}
  F -- 是 --> G[加入记录]
  F -- 否 --> H[Split 八子节点并重分配旧记录]
  H --> E
  E --> D
  U[更新坐标] --> V[按旧坐标 Remove]
  V --> W[删除后 Merge/Shrink 检查]
  W --> A
  Q[球形查询] --> K["计算 d² = (Bounds.ClosestPoint(c)-c)²"]
  K --> J{d² 大于 r²}
  J -- 是 --> X[剪枝]
  J -- 否 --> L[遍历本节点记录 squared distance <= r²]
  L --> M[有子节点则访问八子节点]
  M --> K
  L --> R[返回命中 ID 列表]
```

项目的 Unity 2022.3 走原库 `UNITY_2017_1_OR_NEWER` 分支：用节点 AABB 最近点和平方距离做**精确球与盒相交**，不用扩大盒近似；对节点内记录同样平方距离，不做 sqrt（PointOctreeNode.cs L155–188）。这是区别于 NetOctree 的关键：后者节点扩张立方体剪枝、记录 Vector3.Distance，理论会多访问角落节点，但实际耗时也受环境与实现差异影响，不能归因单项。

举例球 c=(0,0,0)、r=5，某节点 box=[4,6]×[4,6]×[-1,1]；最近点 (4,4,0)，d²=32>25，所以直接剪枝；扩张盒方法却会继续检查，因为盒扩张5后包含原点。两者最终返回球内点应一致。

插入示例：初始边长64、中心原点、最小节点4（适配器）。第9个点进入同一叶且半边长仍≥4则 Split；每次按 X>中心加1、Z>中心加2、Y<中心加4 唯一选子节点。minSize 限制深度，热点叶可存多于8项。删除有坐标版沿唯一路径检测记录；成功才 Count--并尝试 Shrink，一次根缩小；节点且全部孩子为叶、总记录≤8才 Merge。若中心从(8,1,-4)到(8.01,1,-4)，适配器即使未跨节点也 Remove/Add；无原地修改 API。增长失败原库记录错误并退出，不抛 NetOctree 那种异常；适配器校验 Count 后重建或放弃索引。

## 4. AOITest 适配流程（非直接 BoundsOctree）

```text
Build: 克隆 Bounds[]，扫描验证并求最大 half-diagonal；
       点树索引每个中心及数组 ID。Count 不一致则 tree 保持 null。
Update: 检查长度相同；tree == null 则 Build；
        逐一比对中心和尺寸，移动执行 Remove(oldPos) / Add(newPos)；
        删除失败或 Count 不匹配则 Build；尺寸变化重算最大半对角线；
        Array.Copy 复用先前快照。
Query: 输出清空；无树/查询超限制则线性 AABB；
       r = |query.extents| + biggestBodyRadius
       r += 0.001 + 0.000002*(IndexLimit+r)
       GetNearbyNonAlloc(center, r, coarse)
       对候选 ID 使用 bodies[id].Intersects(query)，仅返回精判通过者。
```

BoundingBox 保守球：如果两个 AABB 相交，交点与双方中心距离分别不超过各自半对角线，所以中心距离不超过半对角线之和。例观察盒 extents=(10,1,10)，对象中心(10.5,0,0)且半宽1，中心虽然在盒外，但仍相交；扩球保留该中心再精判。超大实体会放大所有查询成本。IndexLimit=1,000,000，额外松弛约2m；无效 bounds/超界则按适配器回退。当前 UnityOctree adapter 与 NetOctree adapter 大部分逻辑相同，但 Unity 采用 UnityEngine.Vector3、直接 Add 不 catch InvalidOperationException；Count校验在统一输入下验证通过。

## 5. 复杂度与实测

深度 D，节点与对象分布决定成本。均匀时树深度内单点插入/带坐标删除 O(D+叶扫描/局部重分配)，无坐标删除可能遍历全树；球查询 O(访问节点数+被检查点数+输出)，最坏 O(节点+N)。完整动态 Update O(N) 扫描/快照复制，外加 M 个点 Remove/Add，以及尺寸变化再扫描。new 对象和节点以及合并后被 GC 不代表每帧 Unity GC 数值全部来自该库。

| 移动比例 | N帧 | Index avg ms | Query avg ms | core mean / P95 / P99 ms | frame GC KiB |
|---|---:|---:|---:|---:|---:|
|0%|180|0.000|0.113|0.150 / 0.168 / 0.185|13.8|
|10%|180|3.269|0.102|3.404 / 5.533 / 5.896|292.4|
|100%|540|15.128|0.107|15.270 / 17.265 / 22.115|913.7|

来自 AOITest 真实 Unity Editor 2022.3.62f3c1 / Apple M1 Pro 17,689 逻辑实体、统一矩形候选 + 圆形 AOI 10/2m 分区，同一 GameObject 表现。core=Update+Query+Mark+Classify，frame GC 含编辑器及夹具；100%移动三轮。相比 NetOctree core 17.166ms，UnityOctree 15.270ms，在这个 workload 快一些，但两者都远慢于本次 Linear 0.623ms，维护费用远高于查询费用。已有源库52断言及统一动态 oracle 验证通过；无本次重新运行，不代表实时视锥、多个观察者、IL2CPP、BoundsOctree 或真正空间稀疏程度变化已获测试。

## 6. 建议

原算法可学习：精确最近点剪枝、平方距离、按旧坐标删除；不直接采用其频繁 Remove/Add 与动态托管分配。正式 AOI 先以 Linear 为当前已实测动态基线，静态部分可考虑网格，复杂 3D 稀疏地形或多观察者再验证其他树。若引入松散树，应另做脏 slot 增量与保守 Bounds，而非把索引结构的边界当作玩家显影滞回。

## 7. 可定位源码证据

- `Assets/AOITest/TestUnityOctree/Vendor/PointOctree.cs` L17–45 数据与构造，L54–100 Add/Remove，L125–168 查询，L192–230 Grow/Shrink。
- `Assets/AOITest/TestUnityOctree/Vendor/PointOctreeNode.cs` L7–42 类及字段，L155–188 最近点/平方距离精判，L271–332 收缩及八分体，L373–534 分裂合并及定向移除。
- `Assets/AOITest/TestUnityOctree/UnityOctreeCandidate.cs` L10–57 Build；L63–133 Update；L135–179 Query/IndexLimit。
- `Assets/AOITest/TestUnityOctree/README.md` 固定版本及测试范围；`Artifacts/MovingAoiBenchmark-20261221/PerformanceReport.md`、CombinedSamples.csv 与三轮源数据。
