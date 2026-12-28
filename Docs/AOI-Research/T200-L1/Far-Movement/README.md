# 远处动态实体维护：四路源码交叉核查

移入远区不等于从空间索引消失。本专题区分索引维护、观察者查询、网络发送三个成本。下列仅为源码审阅，不含新跑分或生产集成。

- [远处实体在动：本项目 Fixed XZ、Linear、R10 如何维护空间索引](./01-Project-Fixed-Linear-R10.md)
- [远处动态实体是否免维护？Mirror 方格、六边格与本地适配器](./02-Mirror-Upstream-vs-Adapter.md)
- [远处动态实体仍要维护索引吗？两个点八叉树与 Horizon 网格的源码对照](./03-Point-Octrees-and-Horizon.md)
- [远处动态实体：Roost、SpaceHash2 与 Horizon 分别省哪一步](./04-Roost-SpaceHash2-Horizon.md)

历史显示名 `MirrorGridCandidate` 表示本项目的客户端适配器，不是原生 Mirror 网络兴趣管理。将来可将实验展示标签注明为 `MirrorAdapter-FullRebuild`，更准确地说是「有跨格才全量重建」，并非每帧重建。本次未改类名、UI、原始指标或历史 CSV。

## 既有研究索引
[原始20份研究的固定仓库目录](https://github.com/BoyLei/AOITest-AI/tree/02f09758a4d24d7dc347f9ae1ce0f4318a17356b/Docs/LibraryResearch/20261221-DeepDive)。不重复发布已归档正文。

- 01 Linear：连续数组线性扫描
- 02 XZ FixedGrid：AABB 多格登记与增量搬桶
- 03 Mirror Grid2D：中心点哈希九宫格
- 04 SpaceHash2：有界二维密集格表与圆环距离查询
- 05 cloudwu/aoi：移动标记与热点观察对的原理
- 06 FishNet 距离观察条件：源码拆解与设计报告
- 07 godot-networking-poc / Rust 服务端 AOI：共享空间网格、每连接滞回与差量调度
- 08 O2.Horizon：地块流送与 WorldGrid AOI 深入调研
- 09 KBEngine：多轴有序链表与内外 RangeTrigger
- 10 Legends-Of-Heroes：分格订阅 & 双阈值集合
- 11 Luanti：服务器 ActiveObject 全扫描与 known-set 差分
- 12 Mirage NetworkProximityChecker：源码与设计拆解
- 13 nanoflann 深度调研
- 14 NativeTrees 深度调研
- 15 NetOctree 深度调研
- 16 OrthoTree 深度调研
- 17 Roost / roost-kit spatial：增量网格、滞回与跨房间合并
- 18 Unity Netcode for Entities：Ghost 距离重要性机制
- 19 UnityOctree 深度调研
- 20 MackySoft Vision 1.2.1：每相机可见性诊断，而不是 AOI 空间索引
