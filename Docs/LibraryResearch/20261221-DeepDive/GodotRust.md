# 阿福｜godot-networking-poc / Rust 服务端 AOI：共享空间网格、每连接滞回与差量调度

2026-12-21 · 作者稿（最终验收状态见 FinalReview-Afei.md）  
AOITest 基线 879f3fd12bb7c7b9074576b77b3afa54bb4316eb；[Operatorr/godot-networking-poc 固定版本 1e2607e79742ba09fe50bcb010a81521458ea6bb](https://github.com/Operatorr/godot-networking-poc/tree/1e2607e79742ba09fe50bcb010a81521458ea6bb)，原记录仓库声明 MIT。本次通过公开固定版本网页阅读 Rust 源码及 Cargo.toml；没有导入 Rust 源码，没有运行原生编译。

## 1. 架构图：服务端状态订阅与网络调度

```mermaid
flowchart LR
  E["全体 EntityData 快照"] --> G["SpatialGrid<br/>每广播 tick 建表一次"]
  P["PlayerManager<br/>仅已认证 peer"] --> B["BroadcastService"]
  E --> B
  G --> B
  B --> H["每 peer AOI 半径滞回<br/>历史 visible_entities"]
  H --> N["本 tick 可见索引/LOD"]
  N --> S["create_delta_packet<br/>变化字段、退出移除"]
  C["每 peer DeltaStateCache"] <--> S
  S --> Q["schedule：按优先级/欠发时间/bit预算"]
  N --> F["create_full_state_packet<br/>基线"]
  B --> F
  Q --> O["Outbox / ServerPacket"]
  F --> O
  ACK["基线 ACK"] --> C
```

核心发生于 Rust 独立服务端，目的在于限制同步给客户端的逻辑实体和网络带宽，非 Project3D 已获授权逻辑实体之后的表现显隐。没有摄像机方位、FOV、三维视锥、遮挡、资源租约或 FX 播放。全部客户端实际镜头逻辑不在本次核验范围。

## 2. 类型图：Rust struct 与函数

```mermaid
classDiagram
  class EntityData {
    +u16 id
    +Vec2 position
    +u8 animation
    +u16 flags
  }
  class SpatialGrid {
    -f32 cell_size
    -SnapshotMap buckets
    -usize items
    +new(cell_size)
    -cell_of(pos)
    +insert(index,pos)
    +query_radius(center,radius)
  }
  class BroadcastService {
    +f32 aoi_radius
    +f32 aoi_exit_radius
    +f32 lod_near_radius_sq
    +f32 lod_mid_radius_sq
    +usize max_snapshot_bytes
    -SnapshotMap delta_caches
    -SnapshotMap visible_entities
    -SnapshotMap peer_snapshot_bytes
    +broadcast_state_updates()
    +handle_full_state_request()
    +remove_peer()
    +mark_baseline_acked()
    -in_aoi()
    -classify_lod()
  }
  class EntityIdSet {
    -Box words
    +new()
    +insert_all(ids)
    +contains(id)
    +clear(ids)
  }
  class DeltaStateCache {
    -SnapshotMap cache
    -u64 baseline_tick
    -u64 acked_baseline_tick
    -u64 pending_baseline_tick
    -delta_mask_against()
    -update_cache_partial()
    -cleanup_stale_entities()
    +needs_full_state_for_interval()
    +mark_baseline_acked()
  }
  class CachedEntityState {
    -Vec2 position
    -u32 last_tick_sent
    -u16 flags
    -u8 animation
    -bool is_new
  }
  class Candidate {
    -usize index
    -u16 entity_id
    -i64 priority
    -usize encoded_bits
    -u64 ticks_since_last_sent
    -bool pinned
  }
  BroadcastService --> SpatialGrid : per tick
  BroadcastService --> EntityData
  BroadcastService --> EntityIdSet : per tick scratch
  BroadcastService *-- DeltaStateCache : per peer
  DeltaStateCache *-- CachedEntityState
  BroadcastService ..> Candidate : packet staging
```

真实定义在同一文件 rust/server/src/net/broadcast.rs：EntityData、EntityIdSet、DeltaStateCache、SpatialGrid、Candidate、BroadcastService。Outbox、PlayerManager、protocol 类型由文件 import，是调用依赖，不宣称完整阅读其实现。

## 3. 共享网格与 AOI 分类流程

SpatialGrid 的 HashMap 键为 pair(i32,i32)，值为快照下标 Vec。cell_of 采用 floor(pos.x/cell_size)、floor(pos.y/cell_size)，负坐标正确取下整；cell_size 最小1。每次 broadcast 将全部 EntityData 点插入对应单格，**不是**多格对象 Bounds、也不是增量脏 ID 更新。每个已认证 peer 共享本轮 grid。

有效退出半径取 enter/exit 最大值，使用该值1/4作格宽（非正值用256）；所以正常 query 格半径 ceil(effectiveExit/cell)=4，即9×9格，极端参数和浮点边缘须验证。query_radius 取中心所在格，枚举两轴±rCells范围，拼接所有桶元素，距离精筛在调用者。Vec capacity 预先申请 total items（N），即使只命中很少候选；不可称无分配或最优。

```mermaid
flowchart TD
  A["Tick: 重建共享 SpatialGrid"] --> B["遍历已认证 peer"]
  B --> C{"基线仍等 ACK?"}
  C -->|是| B
  C -->|否| D["读取旧 visible ID<br/>写入 prev_visible bitset"]
  D --> E{"AOI 启用?"}
  E -->|否| F["全部实体/LOD_NEAR"]
  E -->|是| G["按 effectiveExit 查询方格候选"]
  G --> H{"候选是自己?"}
  H -->|是| I["无条件入集 NEAR"]
  H -->|否| J{"旧 visible 有该 ID?"}
  J -->|是| K["退出大半径距离平方测试"]
  J -->|否| L["进入小半径距离平方测试"]
  K --> M{"距离 <= 阈值?"}
  L --> M
  M -->|是| N["入集并划分网络LOD"]
  M -->|否| O["忽略"]
  I --> P["全部候选处理完后补 self"]
  N --> P
  O --> P
  F --> R0["removed IDs = 空<br/>保存 current 集合"]
  P --> R["previous - current<br/>保存 current 集合"]
  R0 --> S
  R --> S["生成 Baseline 或 Delta，送 Outbox"]
```

图为概念控制流，P是在所有候选遍历完毕后执行，不是每个候选独立生成包。

伪代码（依据源码改写）：

```text
建立共享空间表(所有逻辑实体)
对每个认证连接:
    若基线尚未确认，略过本轮
    previous = 该连接上次选择的集合
    若 AOI 禁用:
        current = 全部实体，LOD_NEAR
        removed = 空
    否则:
        candidates = 查询最大退出范围覆盖格
        current = 空
        对每个候选:
            若自身，直接加入
            否则 threshold = 已在 previous ? max(enter,exit) : enter
            若平方距离 <= threshold²，加入并计算网络LOD
        若遗漏自身，扫描补找
        removed = previous - current
    保存 current
    生成并排队基线或差量包
```

示例使用上游测试参数 enter=1000、exit=1100（服务器世界单位，不称米）：
- 新怪位于 1000 恰好入集；原已见怪移动至1050继续同步，首次遇到1050却不会加入；
- 已见到1100仍在集合，1101退出；再回1050不会重新加入，直到<=1000。
- 旧集合做差可捕捉瞬移至粗筛之外的实体。关闭 AOI （aoi_radius<=0）全量同步，removed_entity_ids 为空，不计算上述可见集移除差分；后续 cache 清理为独立流程。
- 历史集合是服务器选择的同步范围，不能代表已送达或者客户端已显示。

EntityIdSet 以 1024 个64位字覆盖全部 65536 个 u16 ID（8192字节），contains 位操作O(1)。每广播 tick 两份旧/新集合暂存跨 peer 复用，clear 只按本次使用 id 清对应 word，避免每个连接重新清整块。visible_entities 跨 tick 按连接保存 Vec<u16>。SnapshotKeyHasher 为服务器受控整数键的加乘/旋转组合，不是通用抗攻击哈希，也不是 AOI 区域算法。实体 ID 必须唯一有效；该段未见 slot+generation，不当作 Project3D handle。

classify_lod 用近／中半径平方区分 NEAR/MID/FAR（0/1/2），相应调度惩罚0/4/8，三档都是已入 AOI 的网络更新权重，不等同视觉内/预览/外三区。观察源为服务器玩家位置，没有相机角度和高度。

## 4. 数据传输与预算设计图

```mermaid
sequenceDiagram
  participant B as BroadcastService
  participant C as DeltaStateCache
  participant S as schedule
  participant O as Outbox
  B->>C: 判断需基线或等待ACK
  alt 首次或基线间隔满100 tick
    B->>C: 按实际基线记录重建缓存
    B->>O: 完整状态 Baseline
    Note over B,C: 等准确baseline_tick ACK
    O-->>C: ACK 经外围处理
  else 正常增量
    B->>C: 比较字段、生成变化mask
    B->>S: 变化记录、pinned removals与self
    S-->>B: 当前预算内记录
    B->>C: 按被选择记录及mask更新缓存
    B->>O: Delta Snapshot
  end
```

基线/增量函数与 scheduler 为模块自由函数；Outbox 为发送队列，不能等同实际网络已成功。

基线首发/定期全量，之后只发送位置、动画、flags变化，位置误差0.05单位逐轴比较。按 wire bit 数及包头计算预算；优先级由实体类型重要性 + 距上次发送 tick 数 - LOD距离惩罚 + 字段变化 bonus 合成。自身记录与移除记录 pinned，可超 soft allowance 但不能超硬协议限制，过多 pinned 时用可靠基线替换。等对应基线 ACK 防止增量依赖未就绪数据。未选择字段不提交缓存，新实体的 unreliable FULL 不视作已建立可靠基线。

handle_full_state_request 按已认证请求者和相同滞回参数全量遍历，非共享 grid query；只恢复通过 AOI/计数限制的对象，不应把摄像机的任意拖动解释成服务端授权。建议把远程真实观察授权与表现层观察域分开。

## 5. 复杂度、优劣、适用范围

N=逻辑实体数，P=认证 peer 数，G=候选方格数，Kp=第p个 peer 粗候选数，Vp=当前有效实体数，Hp=旧集合大小，Cp=拟发送变化/退出记录：

|环节|理论成本|说明|
|---|---|---|
|广播 tick Grid Build|O(N)|整表重建，非增量迁格|
|单 peer query|O(G+Kp)|普通配置 G约81，候选 Vec预留 N 容量|
|双阈值与退出|O(Kp+Vp+Hp)|bitset membership；self遗漏例外补找O(N)|
|差量 cache|约 O(Vp+cache size+移除去重代价)|cleanup按位数组，removed_set Vec.contains增加线性开销|
|调度排序|O(Cp log Cp)|紧凑排序键后扫描预算|
|总量|O(N + 各peer查询/差分/排序之和)|共享 grid 成本随 P 摊薄，未实测|
|空间|O(N+每peer可见/cache+临时候选)|两个8KiB bitset共享，但逐连接Vec仍分配|

优点：每 tick建一次，连接独立状态，旧集合差分明确，带宽严格受协议控制。缺点：全量重建，每连接查询全N容量的Vec，不支持 AABB、三维、相机与预取。多连接热点、长时间内存成本仍需实际测量。

**Project3D 借鉴**：previous/current 按 observer 存储、保留稳定身份和代际检查、两阈值滞回；但进屏真实视锥不能漏判。二维候选可复用 Linear/固定网格、三维 Bounds再精判；资源显隐、预取、回收与生命期严格拆分。网络调度预算不能套成加载内存预算。无需引入 Rust 仓作为 Unity 客户端依赖。

## 6. 验证与证据索引（不是 Unity 实测）

- 原隔离调研 Assets/AOITest/TestGodotRust/README.md：云端 clone 503，缺 Rust 工具链，未运行。AOITest 无 adapter、无 dropdown、没有性能排名。
- 本次成功读取[固定 Raw broadcast.rs](https://raw.githubusercontent.com/Operatorr/godot-networking-poc/1e2607e79742ba09fe50bcb010a81521458ea6bb/rust/server/src/net/broadcast.rs) 与 [Cargo.toml](https://raw.githubusercontent.com/Operatorr/godot-networking-poc/1e2607e79742ba09fe50bcb010a81521458ea6bb/rust/server/Cargo.toml)；omega-server 独立 bin，依赖 protocol、sim_core、rusty_enet 等 workspace crates，并非单文件 Unity 项目。未安装或复制。
- 上游定义 aoi_hysteresis_keeps_on_ring_entities（Raw行1833起）、delta_waits_for_exact_baseline_ack_and_carries_observer_position（1035起）、delta_budget_includes_header_and_pinned_removals（1016起）及状态恢复测试（1900起）；是源码测试**未执行**，不视为通过。原源码注释中的历史优化数字也不当作本机性能测量。
- 源码导航（网页 Raw 0基行标签，以方法名为可靠定位）：EntityIdSet 79–106、DeltaStateCache 108–265、SpatialGrid 267–311、schedule 312–397、BroadcastService 416–460、in_aoi 520–527、broadcast 530–691、recovery 694–765、packet 799–979。[GitHub固定文件](https://github.com/Operatorr/godot-networking-poc/blob/1e2607e79742ba09fe50bcb010a81521458ea6bb/rust/server/src/net/broadcast.rs)。
