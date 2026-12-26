# 04 SpaceHash2：有界二维密集格表与圆环距离查询
**彪子｜2026-12-21｜作者稿（最终验收状态见 FinalReview-Afei.md）。AOITest 879f3fd12bb7c7b9074576b77b3afa54bb4316eb；上游固定 SHA 37ed62d9d829bd6bd038bbae7be6f614783560b4。**

## 1. 架构图（上游确有的实现，非 AOITest 接入）
```mermaid
flowchart LR
  A["初始化 cellSize, minX/minY, maxX/maxY"] --> B["SpaceHash2<T>"]
  P["Add(id,x,y)"] --> B
  B --> W["WorldToSpace：取整并 clamp"]
  W --> H["Hash = y * spaceX + x"]
  H --> G["List<Item>[] 密集格表"]
  T["Get / Has / GetOne / Ring"] --> R["按 radius 外接矩形枚举相关格"]
  G --> R
  R --> F["点距离平方筛选<br/>圆或圆环"]
  F --> K["早停、最近点或结果列表排序"]
  B --> C["Clear：清空密集表，回收活动格列表"]
  C --> L["_pool / _activeLists"]
  L --> G
```
这不是字典哈希 sparse-grid，而是已知有限范围的二维数组。Hash 数值直接是行主序数组索引。原库是 Leopotam.SpaceHash，package ru.leopotam.spacehash 2025.9.6，Unity 2021.3 起的声明；还包含3D sibling，但此报告只分析 SpaceHash2。

## 2. 类图（原始源码）
```mermaid
classDiagram
  class SpaceHash2~T~ {
    #List~Item~[] _space
    #float _invCellSize
    #float _minX
    #float _minY
    #int _spaceX
    #int _spaceY
    #List _pool
    #List _activeLists
    +Add(T id,float x,float y)
    +Clear()
    +Has(float xPos,float yPos,float radius,bool selfIgnore) bool
    +Get(float xPos,float yPos,float radius,bool selfIgnore,List result)
    +GetOne(float xPos,float yPos,float radius,bool selfIgnore)
    +HasInRing()
    +GetOneInRing()
    +GetInRing()
    +Space()
    +PointHash()
    +PointSpace()
    #WorldToSpace()
    #Hash()
    #GetList()
    #RecycleList()
  }
  class Item {
    <<struct>>
    +T Id
    +float X
    +float Y
  }
  class SpaceHashHit~T~ {
    <<struct>>
    +T Id
    +float DistSqr
  }
  SpaceHash2 *--> Item : cell lists
  SpaceHash2 --> SpaceHashHit : query result
```
真实 Item 是嵌套 struct，查询结果 struct 在 SpaceHash2 之外。空间固定长宽为 ceil((max-min)/cellSize)，即 C=(nx×ny) 槽；只为实际占用格向池取 List，默认新列表容量64。Space() 和 PointSpace() 返回内部可变容器，调用者必须保证一致性；库没有封装为只读视图。ENABLE_IL2CPP 时原码禁用 NullChecks/ArrayBoundsChecks 优化属性；不代表 Mac Unity/移动端已实测，必须防止非法索引输入。

## 3. 核心算法与设计流程
```mermaid
flowchart TD
  A["查询中心和内外半径"] --> B["r 外接矩形的 min/max cell"]
  B --> C["取格并 clamp 到有限范围"]
  C --> D["row-major 枚举相关 cell"]
  D --> E{"当前 cell 有列表？"}
  E -->|否| D
  E -->|是| F["遍历 Item，计算 dx² + dy²"]
  F --> G{"满足半径/环？"}
  G -->|否| F
  G -->|是| H{"selfIgnore 且 dist² < 1e-4？"}
  H -->|是| F
  H -->|否| I{"查询类型"}
  I -->|Has| J["立即返回 true"]
  I -->|GetOne| K["更新更近或等距 hit"]
  I -->|Get| L["Add(hit)"]
  K --> F
  L --> F
  F -->|"遍历完毕"| M["Get/环 Get：按 DistSqr 排序"]
```
### 数据结构与真实逻辑伪代码
```
nx = ceil((maxX-minX)/cellSize); ny likewise
cellCoord(v,min,n) = clamp(int((v-min)/cellSize), 0, n-1)
hash(ix,iy) = iy*nx + ix
Add:
    idx = hash(...)
    if cell list null: get from reusable pool or allocate; add to activeLists
    append { Id, X, Y }
Clear:
    Array.Clear(_space)
    foreach active list: list.Clear; return to pool
    activeLists.Clear
Get:
    result ??= new List(64), else clear
    scan all cells covered by [q-r,q+r] squared box
    for item: if d²<=r² and not (selfIgnore && d²<1e-4): append hit
    if >1 hit: Sort(OnSort)
GetInRing:
    same external rectangle; accept inner²<=d²<=outer²
```
GetOne 不是第一命中，它遍历全部相关格并更新最近值（<= 导致等距最后遇到者可覆盖）；Has 是首次命中立即结束。两种环查询同理，只接受内外半径平方之间的点。**环形查询不等于滞回**：没有保存前帧状态、没有进入与退出两套阈值、没有不可见/预取/租约管理。

## 4. 实例推导
设 cell=8m、min=(-16,-16)、max=(16,16)，得到 nx=ny=4。位置 P=(-1,3) 算格 (1,2)，hash=9；Q=(4,3) 算格 (2,2)，hash=10。Add 把点坐标和 ID 原样存入对应 List。
- 中心 (-1,3)，radius 6m，扫外接方框格 x=1..2、y=1..3。P d²=0，Q d²=25，均满足半径平方36。当 selfIgnore=true 时 P 被排除；另一个不同 ID 若同坐标也被排除，selfIgnore 并非按实体 ID。
- inner=2、outer=6 的环查询接受 4<=d²<=36，Q 命中、P排除；恰在内或外边界也命中。
- 超有限范围的 x=20 会被登记在最右格 x=3，坐标本身仍20；查询也 clamp 到边缘格，最后用真实点距离拒绝不相交对象。不是越界丢弃，可能导致边缘桶热点。
- 若 Q 移动到 x=9，**没有 Update/Remove**；不能重复 Add 同 ID 当更新（会留下旧条目）。调用者要清表并重建，或重新设计粒度明确的增量适配（尚未实现）。

## 5. 复杂度与需关注的源码风险
令 C=nx×ny，N=登记点数、A=活动桶数、q=查询枚举格数、e=遍历对应列表项数、k=命中数。
- Add O(1) 均摊，首次新桶或 List 扩容会分配；Clear O(C + 活动列表清理成本)，保留池及曾用容量。移动重建 O(C+N+活动列表清理成本)，并非单点更新 O(1)。
- Has 最坏 O(q+e)，可早停；GetOne 同最坏复杂度并不排序；Get/GetInRing 要额外 O(k log k) 排序（正常比较器假设）。
- 空间 O(C+N+已分配列表容量)，固定密集格地图越大、格越小，数组成本越高。
- **源码边界风险**：OnSort (277行) 用 x.DistSqr < y.DistSqr ? -1 : 1，等距不返回0，违背等距比较一致性；可能产生排序不稳定或运行库异常，应加入真实等距多值测试，不能断言已有失败。构造器 cell 大小和空间参数验证只在 DEBUG 宏内；Release 调用侧应显式验证有限值、合法尺寸与乘积上限；半径非法或反序环区间亦未显式保护。
- 原源码允许重复 ID，结果无去重；更大的对象只有中心点，无 Bounds。若想用于 AOITest 的保守矩形，需要用扩大的保守外接圆拿点候选（半径需含最大 extents、矩形对角等），之后以真实三维 Bounds 精筛、稳定 ID 去重，再与统一 oracle 逐帧对照。此过程属于拟议适配，不能当原库支持。

## 6. 证据与实测边界
- 原源码历史云端 Linux .NET 8.0.428 已记 **52/52 合成测试通过**，见 AOITest README 和下载核验；本次没有单独重跑，也没有新的性能或 Unity Player 数字。
- 该库不在 6 个 AOITest 下拉项，不在 5,400 帧 Unity 性能排名，不能用 FixedGrid 或其他同类库的数据替代 SpaceHash2。
- 2026-12-21 完整源归档留在 Reference/TestSpaceHash2/Upstream（Assets 外）。英文/俄文 MIT-ZARYA 保留；若衍生软件提供多语言本地化，需完整支持俄语并保持许可证。仅供当前学习研究，不能将非商用等同不受许可约束。
- 上游 SHA 固定 [37ed62d9d829bd6bd038bbae7be6f614783560b4](https://github.com/UnioGame/spacehash/tree/37ed62d9d829bd6bd038bbae7be6f614783560b4)，归档 SHA256 a6914835873ad2ba755999ecfb63fe1cf8883e1d2fa494a406ab39f6978844ca，hash2.cs blob 7d58ab54b2a575de7de515ef2e2e6e37be203aff。
- 适合学习已知范围内的近邻、圆环检索/快速 Has、列表池复用；不作为当前动态 AOI 直接替换。先改造或复用思想后对比真实项目 workload、相机/独立观察域，保留 Linear-first。

## 7. 源码对应
- [hash2.cs#L18-L65](https://github.com/UnioGame/spacehash/blob/37ed62d9d829bd6bd038bbae7be6f614783560b4/src/hash2.cs#L18-L65)：构造、Add/Clear、表与池。
- [hash2.cs#L67-L189](https://github.com/UnioGame/spacehash/blob/37ed62d9d829bd6bd038bbae7be6f614783560b4/src/hash2.cs#L67-L189)：Has、GetOne 及 ring。
- [hash2.cs#L191-L325](https://github.com/UnioGame/spacehash/blob/37ed62d9d829bd6bd038bbae7be6f614783560b4/src/hash2.cs#L191-L325)：列表查询、比较器、存储转换、struct。
- [AOITest 下载核验及原始目录](https://github.com/BoyLei/AOITest-AI/tree/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Reference/TestSpaceHash2/)、[测试状态 README](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/TestSpaceHash2/README.md)。
