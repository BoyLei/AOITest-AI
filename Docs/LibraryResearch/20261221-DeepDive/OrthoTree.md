# OrthoTree 深度调研｜强子

**作者稿（最终验收状态见 FinalReview-Afei.md）。** 2026-12-21 / AOITest 879f3fd。上游 MIT，[03046e2](https://github.com/attcs/Octree/tree/03046e2e782ac299cfd7f4146f750217e216ba97)；本轮通过 GitHub 内容接口取得固定提交完整 `single_include/orthotree.h` 19,709 源码行，Git blob f47846e90d22f82326e7191a121231de2bd5abe4。源码不在 AOITest Assets，未安装或编译新东西。

## 1. 架构图：具体测试的 managed 点树

```mermaid
flowchart LR
  P[Points: 固定三维坐标数组] --> M[OctreePointM: OrthoTreeManaged]
  M --> C[DynamicHashOrthoTreeCore]
  C --> K[MortonGridSpaceIndexing]
  K --> N[Morton ID 节点容器]
  C --> R[MemoryResource 节点实体ID段]
  Q[摄像机 / 预览位置及半径] --> B[立方体查询范围]
  B --> M
  M --> A[OrthoTreeQueryBase.RangeSearch]
  A --> N
  A --> X[候选点 ID]
  X --> S[夹具严格球判定 d²<r²]
  S --> F[两个独立 band 状态]
```

Morton/Z-order 交错编码多个维度，使一个节点的下级可以由位移/位截取定位，不一定依赖8个引用指针。这里的原库是 N 维点/盒索引，C++模板库，不是 .NET 或 C# AOI 组件；测试使用 **3D 点** 的 dynamic hash core + owning managed 容器，而不是 static linear core 或 loose box variant。后两个只是原库有相应别名，未跑本夹具。公共镜头、资源生命周期、入退出滞回不是该库原功能。

## 2. 类型图：从真实别名下钻

```mermaid
classDiagram
  class OctreePointM {
    <<alias>>
  }
  class OrthoTreeManaged {
    -TOrthoTreeCore m_tree
    -EntityContainer m_entities
    +RangeSearch()
    +Update()
    +Erase()
  }
  class OrthoTreeQueryBase {
    +RangeSearch(range,entities,mode,tolerance,tester)
    +PickSearch()
  }
  class DynamicHashOrthoTreeCore {
    -NodeContainer m_nodes
    -ReverseMap m_reverseMap
    -MortonGridSpaceIndexing m_spaceIndexing
    -MemoryResource m_memoryResource
    +Create()
    +Insert()
    +Update()
    +Erase()
    -BuildSubtree()
  }
  class OrthoTreeCoreBase
  class OrthoTreeNodeData {
    -ChildIndex m_childIndex
    -ChildContainer m_children
    -EntityContainer m_entities
    -Geometry m_geometry
    +GetEntities()
    +GetChildren()
    +HasChild()
  }
  class MortonGridSpaceIndexing {
    +GetLocation()
  }
  class MemoryResource
  OctreePointM ..> OrthoTreeManaged : alias instance
  OrthoTreeManaged *-- OrthoTreeQueryBase : m_tree
  DynamicHashOrthoTreeCore <|-- OrthoTreeQueryBase
  OrthoTreeCoreBase <|-- DynamicHashOrthoTreeCore
  DynamicHashOrthoTreeCore *-- OrthoTreeNodeData
  DynamicHashOrthoTreeCore *-- MortonGridSpaceIndexing
  DynamicHashOrthoTreeCore *-- MemoryResource
```

模板实链：OctreePointM = OrthoTreePointManagedND<3,...> = OrthoTreeManaged<OrthoTreePointND<3,...>>，后者使用连续 PointEntitySpanAdapter、GeneralGeometryAdapterND、PointConfiguration 默认 MinPoint 节点几何存储，并 via OrthoTreeBase = OrthoTreeQueryBase<DynamicHashOrthoTreeCore<...>>。节点容器由配置决定（线性 Morton ID 用配置 UMap，非线性键用 Map）；反向映射是条件配置，不可假定总开启。NodeData 的 3D 八子容器使用 inplace_vector 和位标记（8 children max），实体 ID 存 MemoryResource 的段，而非每节点持有完整三维对象。managed 层同时持有实体数据：`managed` 是该 C++ 命名，不代表 .NET 托管堆。

## 3. 核心流程图：构建与查询

```mermaid
flowchart TD
  E[输入 points 向量] --> A[计算根界与最大深度]
  A --> B[为每实体算 Morton location + ID]
  B --> C[按策略排列 / 筛除越界项]
  C --> D[BuildSubtree 依位置组织节点与ID段]
  D --> R[初始化节点最小几何]
  Q[RangeSearch AABB] --> W{范围退化或根不重叠}
  W -- 是 --> Z[空结果]
  W -- 否 --> F{范围完全覆盖根}
  F -- 是 --> H[快速汇集所有合法ID]
  F -- 否 --> S[深度优先访问节点]
  S --> J{盒重叠}
  J -- 否 --> P[剪枝]
  J -- 是 --> K{节点盒全覆盖}
  K -- 是 --> M[收全集且跳过重复DFS]
  K -- 否 --> L[对当前节点实体逐个做点包含]
  L --> N[继续孩子]
  N --> S
  H --> O[返回 vector ID]
  M --> O
  L --> O
  O --> T[外部严格球过滤与观察域滞回]
```

固定源码 Create：可选根模型空间，否则根据实体算 bounding box；最大深度可选或按实体数和节点目标容量估计。先持实体ID段与 Morton ID数组，坐标位置编码，再生成子树；Parallel 条件进行排序，不能说构建必然排序。既有夹具 `OctreePointM(points,5)` 的第二参数是 **目标节点实体数5，不是深度5**（OrthoTreeManaged 构造 L13181–13192）。默认配置节点目标16；3D 默认深度上限19，实际深度按估计，非每棵固定19。

RangeSearch 点分支：范围任意轴 min>=max 返回空；根不重叠立即返回；根全覆盖按 Core/ID策略快速返回全部；部分覆盖深度优先，节点不重叠 SkipChildren、全覆盖整子树收集（可附 tester）、部分覆盖逐实体 DoesBoxContainPoint 检测再 examiner，可继续孩子。盒索引使用另一个几何类型对应的 Inside/Overlap 分支，不是测试的点模式。RangeSearch 返回新 vector，不是已证明无分配。用户需要真实视锥与方向预取，不能把 box RangeSearch 等同实际相机判定。

### 具体例子

二维截面视为三维 z 维固定，查询半径10的球外接盒[-10,10]×[-10,10]×[-10,10]。完全落入盒的小节点一次收集；盒外节点直接跳过；边缘节点逐点精判。点(9,9,0)在盒中，d²=162>100，外部严格球滤掉；点(9,0,0)在球内通过；点(10,0,0)恰在边界，夹具使用严格小于因此排除。这个严格球边界不等于 AOITest Unity AABB.Intersects 接触计入的契约。

```text
tree = OctreePointM(points, targetPerNode=5)
Query(center,r):
  ids = tree.RangeSearch([center-r,center+r])
  got[i] = (squaredDistance(points[i],center) < r*r) for i in ids
  return got
each observer separately:
  enter = Query(center,100)
  exit = Query(center,110)
  state = wasInside ? exit : enter
```

源码还有 Update/Erase：managed Exchange 旧元素后调用 m_tree.Update，根据 Balanced / ExistingLeaf / LowestLeaf 分派；失败尝试把实体容器换回旧元素。Core 的 Update 实际 EraseBase<true> 再 Insert/InsertIntoLeaf，失败 ErasePostUpdate；不能把 managed 数据回滚理解为所有树失败路径都复原。原库存在更新功能，但这轮测试从头到尾点集合静止，不声称已验证动态移动、越界失败恢复、索引更新成本。

## 4. 成本与实测

Morton 建树需处理 N 个位置及划分，排序配置/分区细节影响成本；常见空间查询在稀疏局部场景有效，但访问节点数+待测对象数+结果数均影响耗时，最坏遍历所有节点或结果，全域快路径仍 O(N) 输出。哈希节点访问通常均摊近常数而非严格保证；额外存储包括 ID段、容器、键、几何与条件反向映射。单个更新需删除/插入，不能宣称全部 O(1)。

**既有 Linux x86-64 / G++14.2**：固定103个点，150帧，两观察者。每个观察者每点验证 enter/exit/历史状态三项，合计150×2×103×3=92,700，再加150次主观察者查询前后不变=92,850检查；另断言边缘翻转130（半径100）变为2（外部100进110出）。这只表明静止点的查询正确性和夹具防抖逻辑，不能声称原库自带该策略。当前无 Linux CPU时间比较、无 Unity 同口径排名、无 Player/IL2CPP/GC/视锥渲染或动态实体更新数据。本轮没重跑 native 测试。

建议借 Morton 编码、节点全覆盖快速收集，再面向 Unity 原生 C# 设计验证；不直接接第三方 C++ 插件，除非目标平台的 native build/interop/增量更新性能经过实测。若只为 AOI，需把 ID 与租约/观察域状态解耦。

## 5. 可定位源码证据

- [固定 orthotree.h](https://github.com/attcs/Octree/blob/03046e2e782ac299cfd7f4146f750217e216ba97/single_include/orthotree.h#L14116) L14116–14137、L14413–14444 真实别名。
- 同文件 L6014–6047 配置默认、存储映射；L6531–6694 节点；L6698–6745 dynamic core；L7186–7258 Create；L8362–8452 Update；L9508–9528 查询继承；L9903–10052 RangeSearch；L13071–13095 managed；L13183–13192 构造；L13622–13694 Update/Erase；L13785–13789 RangeSearch 转发。
- `Reference/TestNanoflann/compare.cpp.txt` L13–31 ORTHO 测试构造与独立球判定，L42–64 观察域状态与断言；`Reference/TestOrthoTree/README.md` 历史运行环境、原始复现命令及边界。
