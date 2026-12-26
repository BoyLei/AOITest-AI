# cloudwu/aoi：移动标记与热点观察对的原理

作者：狗子｜2026-12-21｜作者稿（最终验收状态见 FinalReview-Afei.md）。AOITest `879f3fd`；固定上游 `54660b509d6f91bba24d0307c565a5f355508812`。无明确许可证，仓库仅有自研 C 夹具和说明，不复制上游源或二进制。本轮已直接读固定 GitHub C/H 原始源（仅分析，不下载进项目），结合历史 Linux 原生 13/13 验证，非 Unity 运行。

## 1 架构图

```mermaid
flowchart LR
 A[调用方实体 ID / 世界点 / 模式] --> B[aoi_update]
 B --> C[按 ID 的 map]
 C --> D[aoi_message]
 D --> E[静止与 move watcher 和 marker 四个数组]
 D --> F[hot 候选 pair 链表]
 E --> G[三组 watcher marker 笛卡尔积]
 G -->|中距离候选| F
 G -->|小于半径| H[Near callback]
 F -->|后续距离小于半径| H
 H --> I[调用方自己的关系状态]
```

这不是九宫格/空间哈希，`map` 是 ID 查找不是坐标索引；核心是减少静态-静态关系检测、维护可能接近的热点 pair。并不自动维护客户端呈现、预加载或服务器订阅。Near 回调不是完整 Enter/Leave。

## 2 结构图（C struct 与组合）

```mermaid
classDiagram
 class aoi_space {
   +alloc
   +alloc_ud
   +object
   +watcher_static
   +marker_static
   +watcher_move
   +marker_move
   +hot
 }
 class object {
   +int ref
   +uint32 id
   +int version
   +int mode
   +float last[3]
   +float position[3]
 }
 class map {
   +int size
   +int lastfree
   +slot
 }
 class map_slot {
   +uint32 id
   +object ptr
   +int next
 }
 class object_set {
   +int cap
   +int number
   +slot
 }
 class pair_list {
   +next
   +watcher
   +marker
   +int watcher_version
   +int marker_version
 }
 aoi_space --> map : by id
 map *-- map_slot : array
 map_slot --> object
 aoi_space *-- object_set : four sets
 object_set --> object : pointers
 aoi_space --> pair_list : hot list
 pair_list --> object : refs
 pair_list --> pair_list : next
```

上游 `aoi.c` 的 `object`、`object_set`、`pair_list`、`map_slot`、`map`、`aoi_space` 定义直接对应。源中 `map_slot.obj` 为对象指针（图简写 ptr），arrays 是动态分配的对象指针数组，并非 C# 集合。ID hash 取低位 `id & (size-1)`；初始容量16，满时扩容2倍；冲突链索引 `next`，`lastfree` 用于找空槽。map 中 object 含 ref 计数，hot pair 分别持有 watcher/marker，`version` 记录移动/模式代次。不要把此 version 当成 Project3D slot generation：前者随显著移动递增以让旧 pair 作废，后者主要防退役槽位复用。

## 3 流程设计图

```mermaid
flowchart TD
 A[aoi_message] --> B[flush hot pair]
 B --> C{版本改变或 drop?}
 C -->|是| D[释放 pair 引用]
 C -->|否| E{距离大于20?}
 E -->|是| D
 E -->|否| F{距离小于10?}
 F -->|是| G[Near 回调后释放 pair]
 F -->|否| H[保留 hot pair]
 D --> I[清空四组数组的计数]
 G --> I
 H --> I
 I --> J[扫描 ID map；快照 mode，按两角色分组]
 J --> K[静止 watcher 对移动 marker]
 J --> L[移动 watcher 对静止 marker]
 J --> M[移动 watcher 对移动 marker]
 K --> N[gen_pair: 排除自身; 判断 10 与20]
 L --> N
 M --> N
 N --> O[近距回调; 中距缓存; 远距跳过]
```

说明：flush 实际会遍历整个热链直至结束，图中 C–H 表示每一对的分支；之后才重建数组。半径 `AOI_RADIS=10.0f` 与 `AOI_RADIS2`，距离平方以 XYZ 算；源码未指定 SI 米制，本文5/10/20均为输入世界坐标单位。`aoi_update(space,id,mode,pos)` 先按 id 建/找对象，`w`=watcher、`m`=marker、`d`=drop；角色可组合。新对象、角色变化、相对上次标记位置的移动距离**至少5个世界坐标单位**才复制 `last`、设置 `MODE_MOVE` 并更新 version；每次同步 `position`。不是每次更新都重建全部配对。将掉落对象标记后递减引用；热对还持有时对象可保留，之后清理，引用释放到0才从 map/drop 归还 allocator。未实现多线程安全、回调重入保护不在已核范围，不建议在回调内修改其对象表。

`gen_pair` 比较阈值严格：d<10发 Near，不进入热链；d>20直接跳过；10≤d≤20 新建热对，保留引用与当时 version。`flush_pair` 先检查对象版本或 drop，失效直接释放，不发 Leave；存活 hot 对按实际距离重新判断，小于10回调并释放，大于20释放，中间继续保留。`set_push` 先在 L439 把 `obj->mode` 复制到局部变量 `mode`，L440–455 的 watcher 和 marker 两分支均读取该快照。因此 watcher 分支清除对象的 `MODE_MOVE` 不会影响后续 marker 分支；双角色 `wm` 在移动轮同时进入 watcher_move 和 marker_move，并排除自身对自身的配对。历史夹具使用不同 watcher/marker，未独立测试双角色，但源码分组并不存在上述漏报机制。新对象的角色为空时不属于列表；角色/移动阈值依赖旧标记，需验证实际协议是否支持任意切换。

原创伪代码（简化展示，不是原始 C 实现）：

```text
onUpdate: find-or-create id; change role; update position
          if role changed or move from last >= 5: mark moved; bump version
onTick: recheck hot pairs, release expired; report any hot pair now near
        snapshot mode per object; group watcher and marker independently
        clear stored moved flag (local snapshot still holds it)
        for pairs from three combinations except static×static:
            if same object: skip
            if distance < 10: near callback
            else if distance <= 20: cache pair and versions
```

### 逐步例子和原生测试数据

固定监听者 x=0、标记者初始 x=12，初次判定创建 hot pair。移至9，未超过5个世界坐标单位的移动阈值，但 hot pair 用实时位置重新判定，回调1次并移除 pair。下一轮 x=11 离开，没有 Leave；再回9，距旧标记 x=12 仍小于5，pair 已不在热链，没有新回调。移至4距last达到8，重新参与配对，再发Near；并不是经典 Enter 去重。历史 `cloudwu-fixture.c.txt` 16–32 行：13个采样，其中 12→9、9→4、21→9、观察者 -30→-7、44→7 各1次 Near；9→11、4→21、9→-30、观察者 -7→44 没有 Leave；-30→30 跳过中间区域无中途事件。测试 fixture 11–14 的 expected 与观察计数断言，原始报告记录 GCC 14.2.0 Linux x86-64 13/13，当前本地只存夹具及结果说明，不是本轮独立重跑或原始执行日志。

### 时间、内存与差分

若表容量 H、活跃 hot pairs Q、移动 watcher Wm、静态 watcher Ws、移动 marker Mm、静态 marker Ms，单次 `aoi_message` 结构工作量 Θ(H + Q + Ws×Mm + Wm×Ms + Wm×Mm)，不计回调、内存扩张与散列表碰撞。空间包含 ID map 容量 H、四组对象指针容量、热对数量 Q；最坏大量成对中距对象时 Q 可接近 W×M。按 ID 更新典型良好分布近均摊常量，冲突最坏查链；扩容可能昂贵。源码有 allocator 分配 pair，不能宣称无 GC 或无分配。删除时 map 置空 obj 保留 id 槽和链，增长/回收成本需测。`aoi_message` 没有导出当前 observer set、Leave 事件或三态，因此仅凭 Near 无法还原精确差分；不能把超出20清理热对视为离开事件，也不能由无回调推断不可见。

## 4 适配边界与建议

`Reference/TestCloudwuAoi/README.md` 标明无明确 license；仅原生 Linux x86-64 历史13/13，不存在 Unity selector，不在 6 算法 17,689 实体 benchmark 中，没有毫秒/GC排名。用户允许个人学习不等于可以重新分发未明确授权源码，保持链接及自研夹具，实际集成需另核权利。当前无 C# adapter，无客户端 Camera、三态、预热、资源生命周期接口。

可借鉴“少量移动时尽量不重复检查静态对象”与“候选引用和代次”的思想，但不要照搬5个世界坐标单位的移动阈值，客户端 AoI 正确性必须同帧覆盖真实三维视锥，不能依赖 Near 回调。应保留当前空间 index/linear 真值、观察域三态历史差分、生命周期 generation 与显示阈值分离；移动导致真正变区或相机变化时重判。动态热点可作为预取预测，不作为唯一可见性。待独立测试角色双用、Drop后ID复用、热对爆炸、回调重入、远距离跨阈和静帧成本后才考虑更深借鉴。

## 5 证据索引
- [固定上游 aoi.c](https://github.com/cloudwu/aoi/blob/54660b509d6f91bba24d0307c565a5f355508812/aoi.c)，函数 `map_query`, `map_insert`, `map_foreach`, `aoi_update`, `flush_pair`, `set_push`, `gen_pair`, `gen_pair_list`, `aoi_message`；[原始文本入口](https://raw.githubusercontent.com/cloudwu/aoi/54660b509d6f91bba24d0307c565a5f355508812/aoi.c) 的网页行序号 L8–60（数据结构）、L71–201（map）、L204–241（ref与创建）、L279–363（更新）、L366–399（hot）、L401–477（四组/三组合）。网页展示行序号不同于 GitHub 原文件行号。GitHub 固定 blob eea7bb095027705357bfbbd742a6b48a4b2d30cf 物理行号：aoi_update L343–383，flush_pair L393–420，set_push L436–455（快照 L439），gen_pair/gen_pair_list/aoi_message L457–503。
- [固定上游 aoi.h](https://github.com/cloudwu/aoi/blob/54660b509d6f91bba24d0307c565a5f355508812/aoi.h)，create/new/release/update/message 与回调参数。
- `Reference/TestCloudwuAoi/README.md`（验证及许可证限制）；`Reference/TestCloudwuAoi/cloudwu-fixture.c.txt` 4–14（回调及计数）、16–32（13个样本）。

## 6 互审修订记录
2026-12-21：彪子、旺财、阿福独立指出 set_push 双角色分组误判。已重取固定源码 L436–455，确认局部 mode 快照使两角色共享原始移动标志；修正正文、流程图和伪代码。仍无双角色原生动态测试，不将静态核读升级为实测。
