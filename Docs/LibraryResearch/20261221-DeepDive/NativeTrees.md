# NativeTrees 深度调研｜强子

**作者稿（最终验收状态见 FinalReview-Afei.md）。** 2026-12-21；AOITest 879f3fd。上游固定 [c5a6a15f](https://github.com/bartofzo/NativeTrees/tree/c5a6a15f551deb2e071f76ee86a48e9c962b16df)，NativeTrees 0.1.2 MIT。仓库只保留一个 Octree 主 partial 源文件及 manifest/LICENSE，查询其他 partial 未能获取；下面不能当成完整源码复核。其核心不同于 NetOctree/UnityOctree 的托管对象点树。

## 1. 架构图（实际原始主文件；查询支路为源注释声明，未核实实现）

```mermaid
flowchart LR
  E[外部实体 T 与 AABB] --> I[NativeOctree Insert]
  I --> K[Octant ID 位编码]
  I --> M[六侧 bitmask]
  K --> H["NativeParallelHashMap nodeId→count"]
  M --> O["NativeParallelMultiHashMap nodeId→ObjWrapper"]
  H --> D[叶容量超过阈值递归分裂]
  O --> D
  Q["Range / Ray / Nearest 声明的查询能力"] -. "对应 partial 未取得" .-> H
  Q -.-> O
  C[Clear / Dispose] --> H
  C --> O
```

没有 class 节点对象、没有分配八个空节点；用稀疏哈希记录占用的八分体，几何信息从根 Bounds 和每层位编码计算。原库注释称 Burst/ECS 兼容，主要索引 AABB，可专门插入点；**当前源码注释明确没有 Remove/Update**，建议重建；不是现成 AOI 状态机。视锥明确列 TODO，不得宣称支持。

## 2. 类型图（真实 NativeOctree.cs.txt）

```mermaid
classDiagram
  class INativeDisposable {
    <<interface>>
    Dispose()
  }
  class NativeOctree~T~ {
    <<struct>>
    -int maxDepth
    -int objectsPerNode
    -AABB bounds
    -float3 boundsCenter
    -float3 boundsExtents
    -float3 boundsQuarterSize
    -NativeParallelHashMap nodes
    -NativeParallelMultiHashMap objects
    +Insert(T obj, AABB bounds)
    +InsertPoint(T obj, float3 point)
    +Clear()
    +CopyFrom()
    +Dispose()
    -InsertNext()
    -TryInsert()
    -Subdivide()
    +GetOctantId()
    -PointToOctantIndex()
    -GetBoundsMask()
  }
  class ObjWrapper {
    <<readonly struct>>
    +AABB bounds
    +T obj
  }
  class QuarterSizeBounds {
    <<readonly struct>>
    +float3 nodeCenter
    +float3 nodeQuarterSize
    +GetOctant()
  }
  class ExtentsBounds {
    <<readonly struct>>
    +float3 nodeCenter
    +float3 nodeExtents
    +GetOctant()
    +GetBounds()
    +Contains()
  }
  INativeDisposable <|.. NativeOctree
  NativeOctree *-- ObjWrapper : multimap value
  NativeOctree ..> QuarterSizeBounds : insertion
  NativeOctree ..> ExtentsBounds : bounds traversal
```

NativeOctree<T> where T: unmanaged；持两个 native 容器而非托管子节点。字段存在于 partial 上；查询类型未知不凭空补。构造默认 objectsPerNode=16/maxDepth=8；maxDepth 约束2–10（32-bit uint、每层3位、根哨兵占1位）。构造器没有显式拒绝 objectsPerNode=0；零或非法容量的行为需单独验证。Native 内存仍需管理；Dispose 和依赖 Job 的 Dispose(inputDeps) 都实际存在，CopyFrom 要求参数与根界相同。

## 3. 算法核心：位编码与按需分裂

```mermaid
flowchart TD
  A[Insert AABB 从 root ID=1] --> B[根据 min/max 与父中心比较生成 mask]
  B --> C[对 8 个 octant mask 位与]
  C --> D{符合该 octant}
  D -- 否 --> E[跳过]
  D -- 是 --> F["childID = (parent<<3) | octant"]
  F --> G[按 childID 获取计数]
  G --> H{叶 或已到 maxDepth}
  H -- 否 --> B
  H -- 是 --> I[对象加入 multimap 计数+1]
  I --> J{超过容量且未到 maxDepth}
  J -- 否 --> K[完成此子树]
  J -- 是 --> L[临时复制容量+1条记录]
  L --> M[移除父桶所有对象]
  M --> N[把每个 AABB 复制到所有重叠子桶]
  N --> P[只更新/分裂非空子桶]
```

### 位掩码为什么能节省比较

源 L249–327：点 octantIndex 由三轴 >=center 组成低3位，X=1、Y=2、Z=4；AABB mask 下三位是 min 是否在负侧，上三位是 max 是否在正侧（实际向量扩展生成一个额外高位，预定的6位掩码不使用它）。octant 掩码要求每轴的对应侧存在。只要 (objMask & octantMask)==octantMask 就说明与指定八分体所在半空间重叠；从已重叠的上一层向下传递。Insert 本身没有看到外根 bounds 严格拒绝校验：实际外根/越界行为需独立验证，不宣称支持动态扩根。

例根中心(0,0,0)，对象 min=(-1,2,-1)、max=(1,3,1)，X、Z横跨中心，Y只正侧。它会进入 Y正侧的四个 octants（010、011、110、111）。根哨兵1，因此 child IDs=10、11、14、15。分裂后原父桶的 nodes 值仍保留超容量计数，成为内部节点标记，而不是整棵子树当前对象总数。跨界 AABB 会产生多个副本；实际查询可能须去重（其他 partial 尚未读，不能认定库已经去重）。恰贴中轴 AABB 使用 <=、>=，可进入两侧；InsertPoint 走 >= 单个 octant（但分裂迁移统一走 AABB mask，所以轴上点之后可能重复桶）；这两个分支负载不同。

```text
Insert(obj, box):
  wrapper=(obj,box); InsertNext(1, root quarter size bounds, wrapper, 0)
InsertNext:
  mask=GetBoundsMask(center, box)
  foreach octant whose mask matches:
    child=(parent<<3)|octant
    if !TryInsert(child, next geometry, wrapper, depth): recurse
TryInsert:
  read count; if leaf or maxDepth:
    Add to objects[ID]; set count+1
    if count exceeds threshold and not maxDepth: Subdivide
  else return false
Subdivide:
  copy old bucket into NativeArray Allocator.Temp
  remove old bucket; redistribute all intersected child buckets
  set child counts and recursively subdivide heavy ones; Dispose temp
```

InsertPoint 不递归遍历所有八个候选，多数情况下迭代唯一八分体直到 TryInsert 成功。对范围查询只能确认原注释声明支持 AABB overlap，并在 bitmask 注释明确该技术也用于 range queries；具体遍历、精确 AABB 判定、visitor 接口与去重尚未读。本报告不把推测流程画成已实现。

## 4. 成本和移动策略

点在叶容量受控时插入 O(D) 哈希操作外加分裂搬迁；大 AABB 跨很多子节点，存储/遍历依赖复制次数 R，极端占满全空间时可达与占用叶数成正比，非 O(log N) 通用保证。通常容器访问近似均摊常数；native hash capacity 扩容、并发安全、Burst 实际收益未测。完整清除重建 O(所有对象插入成本)，不适合直接承诺大量动态实体性能。AOI 防抖应存观察域状态及进入/退出阈值，树的空间分割没有防抖语义。

## 5. 验证范围

package.json Unity 最低2021.3，声明 Burst 1.6.6 / Collections 1.4.0。此前 Mac cache 查到1.8.21 / 1.2.4，不是原 manifest 组合；不表示一定不兼容，仅阻塞固定版本验证。**没有 NativeTrees Unity 测试、没有 UI dropdown、没有统一 CPU/GC 数据。** 其 native 内存与 Burst 可能有效，但不能与已经实测的六算法排速度。若未来评估，应使用单独验证项目和锁定依赖，查完整原始 Range partial、移动与大 AABB、重复候选、轴上边界和生命周期，放到相同实体规模与轨迹、Player/IL2CPP 环境比较。学习建议：位编码、稀疏节点、AABB mask 判定可以借鉴；先不要直接引库。

## 6. 证据

- `Reference/TestNativeTrees/Upstream/Packages/NativeTrees/Runtime/Octree/NativeOctree.cs.txt` L14–45 原功能与限制声明；L46–108 字段与构造；L116–242 插入/分裂；L249–341 八分体和掩码；L347–405 值类型；L411–448 复制、释放；L453–484 Gizmos 遍历。
- `Reference/TestNativeTrees/Upstream/Packages/NativeTrees/package.json` 固定版本依赖，`Reference/TestNativeTrees/README.md` 既有阻塞记录。
- 上游固定 GitHub 入口已列；尝试浏览 Octree 文件目录及连接器读取候选 Range 文件未成功，本次未取得其他 partial；保留证据缺口，未补写源文件。
