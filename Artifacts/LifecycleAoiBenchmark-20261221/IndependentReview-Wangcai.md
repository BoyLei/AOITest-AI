# 旺财｜AOITest 死亡/重生性能证据独立验收
2026-12-21 23:36 SGT（Mac 本机）｜RunID 20261221T151708961Z

## 结论：原始数据与历史统计一致（限定范围）

- Status.txt 为 PASS 36/36；4320 个唯一采样（2模式×3运动率×6算法×120帧），25375 个事件。只读当前目录四个数据文件；旧首轮 Interrupted-20261221T151438770Z 显示 RUNNING 35/36，完全排除。
- 依据 AoiLifecycleBenchmark.cs 的 FNV-1a 64位哈希定义，使用 Python 独立从17689活体、初始slot+1 ID重放150个tick（-30至119，含30热身），按slot顺序检查所有 death / respawn；死亡14483、重生10892、最终活体14098。死亡身份不变、重生ID从未重复。4320行的逐tick hash、removed/respawned/events/alive全部匹配。
- 360组运动率×tick的候选数、三区数量、租约、租借归还等计数跨2模式×6算法一致。每行 Inside+Preview+Outside=active_leases；oracle全部PASS。候选精确ID是在Unity测时内部oracle核验；CSV未逐条记录候选ID，不能声称外部独立重放精确ID或重新跑Unity。
- 独立复算828组指标（36×23）的 count/mean/min/max/p50/p95/p99、top5/bottom5含帧号、NA拒绝计数、统计窗口覆盖；均与Summary.txt相符（浮点格式化相对容差5e-8/绝对1e-8；百分位采用 nearest rank ceil(q*n)-1）。所有index_total及core公式逐帧匹配。batch不适用的remove/register为NA；staged诊断三阶段单列。
- GC线程分配探针校准失败，4320行GC均为NA，不是0。GC采样区间含motion/lease及索引到分类，并非算法专属；无帧GC、原生内存和渲染开销。
- 真实Unity Editor单次完整运行，固定种子、17689槽、30fps逻辑时间步、每秒死亡hazard .2、复活延迟.5..2秒。无表现层，非Player/IL2CPP或生产负荷。算法顺序固定且机器背景负荷可能变化；排名只适用本记录，不推断普遍性能。staged多阶段Update是诊断，不代表真实批处理成本。

## 原始文件 SHA-256（验收时）

| 文件 | SHA-256 |
|---|---|
| Status.txt | `65958a8a1c82bcff626748d4717883c82e969eb97118f3f97ecf3d3b5a2fc851` |
| Events.csv | `54e86e43031082680a401442ed26737c10a91befe1632ba7e66014819ecea358` |
| Samples.csv | `5236ad9ba6b78974fe9b18218b433882d6889a768a6a162def24134b86e44f31` |
| Summary.txt | `799800f85cedefef885b2c6c826b0acfa2269da302b3872df10fd50474cca2f2` |

## 独立复算 core 时间（ms，index_total+query+mark+classify）

| 模式 | 运动率 | 算法 | n | Mean | P95 | P99 |
|---|---:|---|---:|---:|---:|---:|
| batch | 0% | Linear baseline | 120 | 1.568 | 2.836 | 4.600 |
| batch | 0% | XZ fixed-grid | 120 | 3.361 | 9.182 | 11.362 |
| batch | 0% | NetOctree | 120 | 5.107 | 6.571 | 7.593 |
| batch | 0% | UnityOctree | 120 | 6.336 | 10.519 | 14.852 |
| batch | 0% | Mirror Grid2D (rectangular adapter) | 120 | 7.365 | 10.275 | 12.191 |
| batch | 0% | Horizon WorldGrid (adapter only) | 120 | 11.373 | 15.933 | 17.256 |
| batch | 10% | Linear baseline | 120 | 6.835 | 11.393 | 14.961 |
| batch | 10% | XZ fixed-grid | 120 | 9.525 | 13.819 | 22.465 |
| batch | 10% | Mirror Grid2D (rectangular adapter) | 120 | 11.299 | 16.242 | 18.423 |
| batch | 10% | UnityOctree | 120 | 15.467 | 21.783 | 27.168 |
| batch | 10% | NetOctree | 120 | 17.575 | 30.895 | 55.198 |
| batch | 10% | Horizon WorldGrid (adapter only) | 120 | 20.317 | 26.265 | 38.793 |
| batch | 100% | Linear baseline | 120 | 6.974 | 10.922 | 17.310 |
| batch | 100% | XZ fixed-grid | 120 | 10.031 | 14.604 | 22.527 |
| batch | 100% | Mirror Grid2D (rectangular adapter) | 120 | 10.815 | 15.210 | 23.174 |
| batch | 100% | Horizon WorldGrid (adapter only) | 120 | 19.835 | 27.180 | 37.693 |
| batch | 100% | UnityOctree | 120 | 59.336 | 82.753 | 94.560 |
| batch | 100% | NetOctree | 120 | 74.255 | 94.424 | 120.731 |
| staged | 0% | Linear baseline | 120 | 7.935 | 11.968 | 20.497 |
| staged | 0% | UnityOctree | 120 | 12.414 | 17.137 | 19.746 |
| staged | 0% | NetOctree | 120 | 12.960 | 16.502 | 18.723 |
| staged | 0% | XZ fixed-grid | 120 | 19.408 | 26.231 | 50.229 |
| staged | 0% | Mirror Grid2D (rectangular adapter) | 120 | 19.869 | 27.433 | 44.541 |
| staged | 0% | Horizon WorldGrid (adapter only) | 120 | 40.217 | 53.440 | 71.847 |
| staged | 10% | Linear baseline | 120 | 7.408 | 11.117 | 15.776 |
| staged | 10% | Mirror Grid2D (rectangular adapter) | 120 | 27.112 | 38.106 | 41.820 |
| staged | 10% | UnityOctree | 120 | 27.435 | 46.159 | 74.426 |
| staged | 10% | NetOctree | 120 | 28.036 | 38.076 | 44.576 |
| staged | 10% | XZ fixed-grid | 120 | 29.156 | 38.675 | 62.364 |
| staged | 10% | Horizon WorldGrid (adapter only) | 120 | 60.477 | 78.699 | 117.108 |
| staged | 100% | Linear baseline | 120 | 8.058 | 14.775 | 21.057 |
| staged | 100% | XZ fixed-grid | 120 | 29.460 | 38.364 | 49.953 |
| staged | 100% | Mirror Grid2D (rectangular adapter) | 120 | 29.682 | 38.928 | 56.922 |
| staged | 100% | Horizon WorldGrid (adapter only) | 120 | 55.893 | 74.115 | 81.976 |
| staged | 100% | UnityOctree | 120 | 71.379 | 91.481 | 100.854 |
| staged | 100% | NetOctree | 120 | 86.548 | 110.723 | 157.390 |

结论：本测量中 Linear 在三个运动率下 batch core 均值第一；staged 同样均值第一，但不可将诊断值解释为正常成本。下一轮7号双层增量网格必须纳入真实事件收集、排队、去重、flush及候选查询成本，按同seed与oracle对照。另做细格4/8/16m、粗格4×细格参数敏感性、Boss尺度变化、边界往返与远近瞬移；需实测，不预判赢家。
