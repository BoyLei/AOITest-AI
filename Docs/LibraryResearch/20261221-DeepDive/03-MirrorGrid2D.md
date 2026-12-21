# 03 Mirror Grid2D：中心点哈希九宫格
**彪子｜2026-12-21｜AOITest 879f3fd12bb7c7b9074576b77b3afa54bb4316eb｜作者稿（最终验收状态见 FinalReview-Afei.md）。**

## 1. 架构图：原库与本工程适配分开
```mermaid
flowchart LR
  subgraph U["Mirror 原始通用 Grid2D"]
    G["Grid2D<T>"] --> D["Dictionary Vector2Int → HashSet<T>"]
    G --> N["GetWithNeighbours：固定 9 格并集"]
    D --> N
  end
  E["AOITest 逻辑 Bounds[]"] --> A["MirrorGridCandidate"]
  A -->|"按中心 floor(x/32,z/32)"| G
  Q["SelectedAoi 查询矩形"] --> A
  A -->|"最大 XZ extents 扩张，拆 disjoint 3×3"| N
  N --> K["复用 neighbours HashSet"]
  K --> F["真实 Bounds.Intersects"]
  F --> ID["候选数组 ID"]
  A -->|"过大查询或 int 边界"| L["完整线扫保护"]
  L --> ID
  ID --> Z["公共三态判区 / 表现"]
```
原库固定提交 [ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8](https://github.com/MirrorNetworking/Mirror/tree/ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8)，MIT，已下载原始 Grid2D.cs，Git blob d55771357de4434f362dc78ceafa621d3246e0b2，非 Mirror 全套网络 AOI 本次测试。它只是通用二维键集合，既不认识 Bounds，也不认识观察者距离、网络连接、摄像机、缓冲和事件。下拉项实际使用本项目矩形适配器，不能当整个 Mirror 网络框架性能。

## 2. 类图
```mermaid
classDiagram
  namespace Mirror {
    class Grid2D~T~ {
      <<struct>>
      -Dictionary grid
      -Vector2Int[] neighbourOffsets
      +Add(Vector2Int position,T value)
      -GetAt(Vector2Int position,HashSet~T~ result)
      +GetWithNeighbours(Vector2Int position,HashSet~T~ result)
      +ClearNonAlloc()
    }
  }
  class IAoiMovingCandidate {
    <<interface>>
    +Build(Bounds[] input)
    +Update(Bounds[] updated)
    +Query(Bounds volume,List~int~ results)
  }
  class MirrorGridCandidate {
    -CellSize = 32
    -Grid2D grid
    -HashSet~int~ neighbours
    -Bounds[] bodies
    -Vector2Int minOccupied
    -Vector2Int maxOccupied
    -float extentX
    -float extentZ
    -Populate()
    +Build(Bounds[] input)
    +Update(Bounds[] updated)
    +Query(Bounds volume,List~int~ results)
  }
  IAoiMovingCandidate <|.. MirrorGridCandidate
  MirrorGridCandidate *--> Grid2D : composition T=int
```
Grid2D 为 struct 包含字典引用及九个偏移数组；不意味着无堆分配，浅复制会共享这些引用。构造预分配字典，Unity 2021.3+ 新格 HashSet 初始容量128；GetAt 逐一 Add 到外部结果集合（避免 UnionWith）；GetWithNeighbours 先清结果、逐九 offset 取值；ClearNonAlloc 遍历字典值清 HashSet 而**保留所有旧格键**。没有逐对象 Remove，也没有原生世界坐标→格转换。

## 3. 核心设计与矩形适配流程
```mermaid
flowchart TD
  A["Build/Populate：中心点登记 + occupied bounds + 最大 extents"] --> U["Update：比较旧/新中心所在 32m 格"]
  U --> V{"任意一项跨格？"}
  V -->|否| W["全部快照替换；更新最大 extents"]
  V -->|是| X["ClearNonAlloc；全量 Populate"]
  W --> Q["Query：按最大 extents 扩大矩形"]
  X --> Q
  Q --> C["限制查询格到 min/maxOccupied"]
  C --> E{"范围为空？"}
  E -->|是| R["返回空列表"]
  E -->|否| P{"3×3片区估计过大或近整数极限？"}
  P -->|是| L["全量 Bounds.Intersects"]
  P -->|否| N["非重叠片区：每次从 min 开始步进 3"]
  N --> H["GetWithNeighbours(start+1), 清复用 HashSet"]
  H --> F["测试每个 ID 当前 Bounds.Intersects"]
  L --> R2["输出相交 ID"]
  F --> R2
```
### 原库调用抽象和适配器实际伪代码
```
Grid2D.Add(cell, id):
    if key missing: new HashSet
    set.Add(id)
Grid2D.GetWithNeighbours(cell,result):
    result.Clear()
    for offset in precomputed offsets[9]:
        for item in dictionary[cell + offset] if present:
            result.Add(item)
MirrorGridCandidate.Update(updated):
    compare Cell(old.center) vs Cell(new.center) over ids
    if any changed: bodies=updated; grid.ClearNonAlloc(); Populate()
    otherwise: bodies=updated; extentX/Z=global max of new extents
MirrorGridCandidate.Query(volume):
    clamp floor((volume.min-maxExtent)/32) .. floor((volume.max+maxExtent)/32)
    split integer cell ranges into disjoint 3x3 patches
    if too many patches or extreme coordinate: full scan
    for each patch: use native Grid2D.GetWithNeighbours(center)
        filter via Bounds.Intersects(volume)
```

## 4. 具体例子
设 32m 格，A 中心 x=31,z=20，A extents.x=2m。其 Bounds x=[29,33]；Query x=[32,34] 只按中心所在格直接查，可能漏掉 A。适配器用全局最大 extents（假设2）把 x 查找扩为 [30,36]，覆盖 cellX=0,1，再精筛。若查询覆盖格 x=0..4，拆片中心 x=1,4，分别访问 0..2、3..5，不重复；末片多访问的格5由 Bounds.Intersects 剔除。每个 ID 仅按中心登记一次，与 FixedGrid 多格登记不同，因此不需要额外全查询去重；单个片区 HashSet 本身去重。
A x31→31.5（格内）：只替换快照，真实精筛仍准确；A x31→33（跨格）：**由于原 Grid2D 无 Remove，本适配器清空整网格并全量 Populate**，不是增量搬迁一项。其它对象没动也重新 Add。无跨格仍会扫完整 N 并统计大小；有跨格时提前终止比较再 Populate。
真实线扫保护式为 patchesX > bodies.Length/9L/patchesY 或接近整数极限。它估计格访问量，并非测得的更快阈值。若查询空，先返回，避免除零。格索引边界 floor 与几何边界分别处理。

## 5. 复杂度、性能和局限
- Build O(N) 预分配数据结构；Grid2D Add 平均哈希 O(1)，冲突与扩大容量会增加成本。
- Update 无跨格 O(N)，跨格清历史格的 sets（遍历所有历史桶，并涉及当前容器清理成本）+ 全量 O(N) 重填。更不适合频繁跨格大地图的动态数据。
- Query 约 O(P×9 + E)，P=3×3片区数、E=被读的元素及 HashSet 插入/遍历，外加每项 AABB 精筛；退化 O(N) 全扫。静态桶32米很粗，可能比8米自研 grid 检索更多元素。密集热点和宽镜头下开销更高。不能把原库与适配器的具体32m选择当普适值。
- 原库清空保留旧桶，为减少反复扩容而付出驻留内存；超大地图历史格会增长。无单项删除/生命周期代际、滞回、预取、视锥；二维中心只在适配器加 max extents 后获得矩形 AABB 查询的保守覆盖。极端输入位置、可变 N、多线程未纳入本次定向性能测量。

### Unity 真实基准
同一 17,689 实体、Unity 2022.3.62f3c1 Editor / M1 Pro Metal，200×200m，1.5m 间隔，GameObject、固定圆形 10/2/30（**不是原九宫格可见性测试**）。
| 移动比例 | 帧数 | 更新均值 ms | Query均值 ms | 核心均值 ms | P95 ms | P99 ms |
|---|---:|---:|---:|---:|---:|---:|
| 0% | 180 | 0.000 | 0.482 | 0.518 | 0.562 | 0.582 |
| 10% | 180 | 1.678 | 0.464 | 2.177 | 2.819 | 2.960 |
| 100% | 540 | 1.829 | 0.460 | 2.323 | 2.474 | 2.563 |
静态时比 Linear 0.623ms 略快但明显慢于 FixedGrid 0.131ms；动态100%慢于 Linear 0.623ms 和 FixedGrid 1.745ms。对比反映真实适配器及今天的相同负载，不应说明 Mirror 网络原有观察者流程必然更差。候选 ID/租约/三态 oracle 显式过关，非 IL2CPP、真实网络或多相机测试。

## 6. Project3D 取舍（建议，不是已接入）
值得参考的是易读九格偏移、HashSet 容器复用，以及中心点分桶与查询扩张方法。若用于广域视觉，应独立实现可变矩形/真实斜视几何、对象大小分层以及跨格增量 Remove/Insert；借鉴算法思想而不因为 Mirror 是网络库引入整个网络栈。真正生产主/预览观察域要有独立可见状态；网格分区不等价显示区域，更非滞回。现有证据支持动态 Linear-first，Mirror 作为学习参考。

## 7. 证据
- [原始 Grid2D.cs#L10-L102](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/TestMirror/Vendor/Grid2D.cs#L10-L102)：原结构、9邻格、ClearNonAlloc。
- [适配器 MirrorGridCandidate.cs#L11-L134](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/TestMirror/MirrorGridCandidate.cs#L11-L134)：32m、中心登记、更新策略、范围扩张、片区、防退化。
- [TestMirror README](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/TestMirror/README.md)：固定版本和 blob；[SelectedAoi.cs](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/SelectedAoi.cs#L69-L169)：公共分类。
- [原始实测数据及统一报告](https://github.com/BoyLei/AOITest-AI/tree/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Artifacts/MovingAoiBenchmark-20261221)：本次读取既有结果，未重新跑 Unity。
