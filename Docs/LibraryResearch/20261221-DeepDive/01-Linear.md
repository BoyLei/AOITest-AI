# 01 Linear：连续数组线性扫描
**彪子｜2026-12-21｜源码基线 879f3fd12bb7c7b9074576b77b3afa54bb4316eb｜作者稿（最终验收状态见 FinalReview-Afei.md）。**

## 1. 架构图：先看全链路
```mermaid
flowchart LR
  E["EntityCatalog：EntityData[]"] --> M["EntityMotion.Advance：写下一帧 Bounds[]"]
  M --> U["SelectedAoi.Update"]
  U --> L["LinearCandidate：替换 items 引用"]
  Q["Target + AoiConfig"] --> S["SelectedAoi.Query：矩形 AABB"]
  L --> S
  S --> B["逐项 Bounds.Intersects"]
  B --> ID["候选 ID 列表 + epoch 标记"]
  ID --> Z["遍历 Active 租约，ZoneAt 圆形三态"]
  Z --> P["AoiPresentation"]
  C["Camera 六平面"] --> F["TestPlanesAABB：独立 InCamera 统计"]
  E --> F
```
这个是 AOITest 自研基准，不是第三方库；只负责候选检索，不负责资源、相机、网络或实体生命周期。现有测试的相机判定独立统计 InCamera，并非已实现完整的生产级视锥预加载。

## 2. 类图（真实类与主要字段）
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
  class LinearCandidate {
    -Bounds[] items
    +Build(Bounds[] bodies)
    +Update(Bounds[] updated)
    +Query(Bounds volume, List~int~ results)
  }
  class SelectedAoi {
    -List~IAoiCandidate~ options
    -List~int~ ids
    -int[] marks
    -int epoch
    -Bounds[] bodies
    +Update(Bounds[] updated)
    +Query(Vector2 center)
    +Zone(int id, Vector2 center) int
    +ValidateQuery() bool
  }
  class EntityCatalog {
    -EntityData[] data
    +SetPosition(int index, Vector3 position)
    +BuildIndexBounds() Bounds[]
  }
  IAoiCandidate <|-- IAoiMovingCandidate
  IAoiMovingCandidate <|.. LinearCandidate
  SelectedAoi o--> IAoiCandidate
  SelectedAoi --> EntityCatalog
```

## 3. 核心设计/更新流程
```mermaid
flowchart TD
  A["Build：保存初始 Bounds[] 引用"] --> B["AdvanceMotion：写复用的下一帧数组"]
  B --> C{"Update：数组有效、长度一致？"}
  C -->|否| X["ArgumentException"]
  C -->|是| D["items = updated；交换双缓冲"]
  D --> E["Query：清空复用 List"]
  E --> F{"还有未遍历的 ID？"}
  F -->|是| G{"当前 Bounds 与 queryVolume 相交？"}
  G -->|是| H["Add(id)"]
  G -->|否| F
  H --> F
  F -->|否| I["SelectedAoi：mark[id] = epoch"]
  I --> J["Active 逐个分类，比较中心点距离平方"]
  J --> K["zone 改变时才更新状态颜色；Publish 仍更新位置"]
```
### 核心实现（忠实伪代码，非建议改造）
```csharp
Build(bodies):
    items = bodies;
Update(updated):
    require updated != null && items != null && updated.Length == items.Length;
    items = updated;
Query(volume, results):
    results.Clear();
    for i in [0, items.Length):
        if items[i].Intersects(volume):
            results.Add(i);
```
实体数量与顺序保持不变是 IAoiMovingCandidate 契约。外部 EntityData 的 EntityId 是长整型持久身份，检索结果却是紧凑的数组下标 int。双缓冲现成：AoiDemo.AdvanceMotion 先写 nextMotionBounds，再 Update、交换 frustumBounds 与 nextMotionBounds，避免下轮修改当帧快照；没有每帧复制数组或建立树。Build 与 Update 本体 O(1)，不代表生成 Bounds 快照 O(1)：EntityMotion.Advance 遍历全体并写入，另记 Motion_ms。

## 4. 如何分类：具体例子
假设观测中心 (100,100)，内圈 10m、缓冲 2m、创建范围 30m。Query 将世界 XZ 的 [88,112]×[88,112] 转为 3D AABB，高度区间约 [-0.005,1.205]（测试高度 1.2m）。如果胶囊根坐标分别为 A=(106,100)、B=(111,100)、C=(111,111)，三者 Bounds 均可相交矩形；中心点距为 6、11、约15.6m，因此 A 内、B 预览、C 外。Bounds 判相交与中心点判圆是两层不同语义，大对象中心在圆外时有可能进入候选但分类为外；投产需改为保守 bounds/真实视锥精判，不能把现有点分类当 3D 可见性。

SelectedAoi.Query 采用整型 epoch 标记候选，避免每次清空完整 marks 数组；epoch 达 int.MaxValue 后清零并从 1 计数。Zone(id) 未被当前 epoch 标记直接外；被标记则根据实体位置计算平方距离。AoiDemo 只遍历租约 Active，SetZone 已相同则返回，租约退出时清为 -1。Presentation.Publish 仍刷新移动实体的位置，颜色/状态未变不等于表现层完全未更新。**这里的 2m 缓冲区只是三个几何区，不是根据前一帧状态切换不同阈值的滞回。** 实际边界反复移动会触发状态变化；尚未实现生产预算与独立观察域。

## 5. 性能与复杂度
- 查询 O(N)，输出列表 O(K)，N 为总逻辑实体；索引不额外维护空间分区。Build/Update O(1) 引用替换，生成全体快照 O(N) 独立计。
- Query 顺序遍历 Bounds[]，无哈希、树节点分配或重插；结果容器创建时预留实体数，重复查询 Clear 再 Add。不能由此宣称真实运行零 GC（GC 主线程校准不可用）。
- 多观察者若逐个独立查询，约 O(V×N)，V 为观察域数；目前只测单主观察域，不知道两个观察域以及端侧 IL2CPP 的收益。

### 实测：2026-12-21 AOITest Unity Editor
200×200m、17,689 个逻辑实体、1.5m 间隔，固定圆形 10/2/30 与 GameObject，Mac M1 Pro Metal / Unity 2022.3.62f3c1。预热 30、实采 180/组；100%三轮合计540帧。核心 = 每帧 Index_update + Query + Mark + Classify 之后统计，并非 GPU 或总帧。

| 移动比例 | 帧数 | Index update 均值 ms | Query 均值 ms | 核心均值 ms | P95 ms | P99 ms |
|---|---:|---:|---:|---:|---:|---:|
| 0% | 180 | 0.000 | 0.587 | 0.623 | 0.658 | 0.672 |
| 10% | 180 | 0.001 | 0.582 | 0.618 | 0.658 | 0.695 |
| 100% | 540 | 0.001 | 0.588 | 0.623 | 0.660 | 0.702 |

同口径固定网格的 0%/10%/100% 核心均值 0.131/1.692/1.745 ms；Linear 静态较慢，动态在本适配和负载上胜出。全部算法 30 组、5400 帧正确性 oracle 通过（候选 ID/三态/租约）；该数据只支持已经测过的移动模式、数量和硬件，并不证明所有 Linear 都比所有 grid 快，不外推静态-动态混合拓扑或移动端。

## 6. 对 Project3D 的应用建议（拟议，不是已经实现）
优先保留被动更新的实体身份与逻辑坐标、紧凑 bounds 表、独立 observer 的状态与租约。向 Linear 输入真实逻辑表，粗筛保守 XZ，三维 AABB 与六平面处理高空 FX，独立状态外壳防边界抖动。不要将 AOITest 的 EntityCatalog 固定数组下标直接作为生产长期句柄；使用已经讨论的 slot + generation 验证实体退役和重用。静态地表可以再做固定网格对比；需要真实设备多观察域、瞬移和频繁出入测试后决定。

## 7. 源证据（HEAD固定，行号为本轮读取）
- [AoiRegistry.cs#L59-L93](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/AoiRegistry.cs#L59-L93)：完整 LinearCandidate。
- [IAoiMovingCandidate.cs#L5-L11](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/IAoiMovingCandidate.cs#L5-L11)：稳定快照契约。
- [SelectedAoi.cs#L69-L169](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/SelectedAoi.cs#L69-L169)：Query、epoch、oracle、分类。
- [EntityData.cs#L50-L135](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/EntityData.cs#L50-L135)、[EntityMotion.cs#L110-L123](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/EntityMotion.cs#L110-L123)：实体数据与下一帧快照。
- [AoiDemo.cs#L458-L555](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/Core/AoiDemo.cs#L458-L555)：双缓冲、租约、分区和相机。
- [真实实测报告/原始 CSV](https://github.com/BoyLei/AOITest-AI/tree/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Artifacts/MovingAoiBenchmark-20261221)：本次沿用原始数据，未重新跑重型 Unity。
