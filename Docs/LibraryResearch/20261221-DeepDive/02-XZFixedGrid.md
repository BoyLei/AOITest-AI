# 02 XZ FixedGrid：AABB 多格登记与增量搬桶
**彪子｜2026-12-21｜源码基线 879f3fd12bb7c7b9074576b77b3afa54bb4316eb｜作者稿（最终验收状态见 FinalReview-Afei.md）。**

## 1. 架构图
```mermaid
flowchart LR
  E["逻辑实体 EntityCatalog"] --> B["稳定 Bounds[] 双缓冲"]
  B --> I["GridCandidate：8m 空间桶"]
  I --> D["Dictionary long → List ID"]
  U["旧、新 Bounds 所占格矩形"] --> I
  O["观察中心与预览半径"] --> Q["SelectedAoi：候选 AABB"]
  Q --> S["枚举重叠格"]
  D --> S
  S --> T["seen[] + epoch 去重"]
  T --> A["3D Bounds.Intersects 精筛"]
  A --> R["候选 ID 列表"]
  R --> Z["SelectedAoi：三态分类"]
  Z --> P["Active 租约与表现"]
```
这里有**两种不同的格子**：索引内部 Cell=8m（GridCandidate 100行），场景方形九宫格判区 cell=Inner×2/3（SelectedAoi 155行），分别用来加快查找和决定显示语义，不能混为一谈。性能基准统一 ForceCircle=true，避免不同几何形状造成不可比较结果。

## 2. 类图（本项目自研，无上游库）
```mermaid
classDiagram
  class IAoiCandidate {
    <<interface>>
    +Name
    +Build(Bounds[] bodies)
    +Query(Bounds volume, List~int~ results)
  }
  class IAoiMovingCandidate {
    <<interface>>
    +Update(Bounds[] updated)
  }
  class GridCandidate {
    -Cell = 8
    -Dictionary grid
    -Bounds[] items
    -int[] seen
    -int epoch
    -Bucket(float v) int
    -Key(int x,int z) long
    -Add(long key,int id)
    +Build(Bounds[] bodies)
    +Update(Bounds[] updated)
    +Query(Bounds volume,List~int~ results)
  }
  class SelectedAoi {
    -List~int~ ids
    -int[] marks
    +Query(Vector2 center)
    +Zone(int id,Vector2 center) int
  }
  IAoiCandidate <|-- IAoiMovingCandidate
  IAoiMovingCandidate <|.. GridCandidate
  SelectedAoi --> IAoiCandidate
```

## 3. 核心设计图
```mermaid
flowchart TD
  A["Build：清 grid、分配 seen[]"] --> B["遍历 Bounds min/max 所覆盖的 XZ 格"]
  B --> C["每格 Add(key, ID)（max恰在格边界仍保守纳入）"]
  C --> D["Update：遍历全部 ID"]
  D --> E{"旧、新格矩形完全相同？"}
  E -->|是| H["保留入桶登记"]
  E -->|否| F["old-new：List.Remove(id)"]
  F --> G["new-old：Add(key,id)"]
  G --> H
  H --> I["items = updated"]
  I --> J{"Query：还有候选格/ID？"}
  J -->|无| O["返回 results"]
  J -->|有| K
  K{"本 epoch 已扫描此 ID？"}
  K -->|是| J
  K -->|否| L["seen[id]=epoch"]
  L --> M{"当前 AABB 与查询相交？"}
  M -->|是| N["results.Add(id)"]
  M -->|否| J
  N --> J
```
### Build / Update / Query 真实伪代码
```
cell(v) = floor(v/8)
key(x,z) = ((long)x << 32) | (uint)z
Build = 对每个 Bounds，登记其 min..max 覆盖的全部 x、z 格
Update = 对全量 ID 比较 old / new 覆盖矩形；相同跳过；
         old 外于 new 的格子执行 List.Remove(id)；
         new 外于 old 的格子 Add；最后 items = updated
Query = 清输出，epoch++（到达上限时清 seen[]，罕见 O(N)），遍历查询 AABB 涉及格；
        未 seen 的 ID 只测一次当前 Bounds.Intersects，输出相交者
```
整数 Key 高32位为有符号 x，低32位保留 z 的二进制位，因此负坐标也能区分，不是简单把 x、z 相加。Mathf.FloorToInt 明确对负数向下取整（如 -0.1→-1）。X、Z 的重复登记是为了 AABB 覆盖完整；Y 在最后的 3D Bounds.Intersects 中验证。

## 4. 逐步例子
8m 格：G(0,0) 覆盖 X/Z [0,8)，G(1,0) 为 X[8,16)。A 实体 bounds X=[7.5,8.5], Z=[2,3]，同时登记两个格。B bounds X=[8.1,8.8]，登记 G(1,0)。
- A 从 x=8 移到 x=8.2，min/max 仍跨 8，既有登记不变；实际 Bounds 快照仍刷新。
- A 再移至 X=[8.1,9.1]：old-new 只移出 G(0,0)，G(1,0) 原样保留。若 A 反向跨界，Add 回 G(0,0)。
- Query X=[7,9], Z=[0,4]，两个格都访问；A 若在双格中出现，seen[id] 保证只做一次相交、输出一个 ID。超出查询的同桶对象由 3D AABB 精筛。
- SelectedAoi.UsesGrid 开启时，**显示**九宫格网心中心会按 Inner×2/3 对齐，区间用 Chebyshev 距离 max(abs(dx),abs(dz))；ForceCircle=true 时，原本格桶仍相同但用平方欧氏距离。两个概念独立。
格桶增量搬迁只降低索引更新次数，仍非表现层滞回；真正防抖需要前状态与不同进入/退出阈值、保留集合追踪。

## 5. 复杂度与瓶颈
令 N 为实体总数，B 为所有登记格次数，q 为查询覆盖格数，e 为查询内遍历的 bucket entry 次数，u 为跨格变化数，b 为受影响格列表长度。
- Build O(B)；若每个对象小于格边长，B 通常近似 N，但超大 Bounds 会多格登记。
- Update 无论真正移动几个都遍历 N，并计算旧/新矩形各四个边界格坐标，共八个坐标，再比较四对边界。改动格子使用 List.Remove(id)，需要扫描列表并挪元素，单次最坏 O(b)。并非 O(u) 增量事务，也未建立 ID 到 bucket 槽位反向索引。
- Query O(q + e)，近似平均字典查找 O(1)；seen 标记让每个候选只做一次真正 AABB 相交。极端一格热点或巨大覆盖会接近/超过全量遍历。
- grid 是字典+List，每次首次遇新格创建列表。Remove 后没有删空桶，长期移动会保留曾到过的格；这不等于永不分配。seen 数组 O(N)，grid 存储 O(B + 已访问桶数)，初始建表可能分配。非零 GC 不能归因于单个算法，因为当前线程校准失败。
- 不处理实体增长/缩小（Update 长度不同会抛出），不处理多线程快照访问，异常超大格范围未见专门退化保护。实际本工程限定200m场景，输入范围受控。

### Unity 真实对照（与 Linear 同一几何/表现/轨迹）
| 移动比例 | 帧数 | Index update 均值 ms | Query 均值 ms | 核心均值 ms | P95 ms | P99 ms |
|---|---:|---:|---:|---:|---:|---:|
| 0% | 180 | 0.000 | 0.095 | 0.131 | 0.145 | 0.179 |
| 10% | 180 | 1.570 | 0.088 | 1.692 | 1.763 | 1.813 |
| 100% | 540 | 1.624 | 0.088 | 1.745 | 1.846 | 1.892 |

17,689 逻辑实体，Unity 2022.3.62f3c1 Editor / M1 Pro Metal，200×200m，固定 10/2/30 圆形，GameObject，速度0.25–1.1m/s，30预热。核心=每帧更新+Query+Mark+Classify。静态查询显著快于 Linear；动态查询依然快，但 Update 全量计算与维护吞没优势；10%场景 1.570ms 更新已大于 Linear 0.618ms 总核心，不代表经脏 ID 更新、dense swap-remove 优化后的新设计也必然落后。静态成立的候选 oracle 及动态 oracle 均已在统一实验通过，不等于真实 Player、生产超大 Bounds、跨场景和多观察域性能已验。

## 6. Project3D 借鉴（提案）
1. 逻辑 Entity.Data 仍唯一权威；若实现增量网格，显式把有坐标/Bounds 变化的实体 ID 通过桥接集中到脏集，而非所有活动实例每帧调 AOIManager。
2. 格内索引记录可采用 list + ID→槽位映射与 swap-remove，或用 fat bounds 减少重复搬桶；不改变真实包围盒，查询仍用精确 bounds。大型实体多格登记或专门列表，退场做代际检查。
3. 先把网格作为静态层候选，动态 Linear-first。混合拓扑、切换阈值、独立主/预览观察域及 Player/IL2CPP 必须另测，不凭此数据宣告上线。

## 7. 源码及数据证据
- [AoiRegistry.cs#L98-L228](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/AoiRegistry.cs#L98-L228)：真实 GridCandidate 完整实现，100–107 数据，109–138 Build/Add，143–189 Update，191–227 Query。
- [SelectedAoi.cs#L37-L169](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/SelectedAoi.cs#L37-L169)：公共 Query/分类，非格桶功能。
- [AoiDemo.cs#L458-L545](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/AoiDemo.cs#L458-L545)：快照、租约及独立 InCamera。
- [AoiDemo.Benchmark.cs#L185-L270](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/AoiDemo.Benchmark.cs#L185-L270)、[性能报告与 raw CSV](https://github.com/BoyLei/AOITest-AI/tree/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Artifacts/MovingAoiBenchmark-20261221)：报告沿用既有实测，未重跑 Unity。
