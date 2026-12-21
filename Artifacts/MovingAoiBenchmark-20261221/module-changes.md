# 已完成修改
- 阿彪：NetOctree / UnityOctree 直接使用原生 Remove(old)+Add(new)，保留原 Vendor 和静态 Build/Query；处理无效边界/索引失败回退。
- 强子：Linear 快照切换，FixedGrid/Horizon 占格差增删，Mirror 原始 API 无删除，跨格才 ClearNonAlloc 重填。
- 阿福：AoiPerformanceStats 固定 sample 窗与 Top/Bottom 5 组带 frame ID，非有限值拒收；增加 live 极值选择。
- 阿飞：EntityMotion 固定种子、双缓冲 Bounds、真实 EntityCatalog 位置刷新、动态租约增减、GO Transform 更新、GPU/mesh slot 数据刷新、SelectedAoi 更新和候选 oracle、统一性能基准及 Editor 显式触发。
- UI：动态实体开关和 Inspector 移动比例 (默认100%)；Run moving benchmark；Extremes 按指标查看 min/max、Top/Bottom 5；本轮 Play 请求已应用 UI Scale 2.5 / Minimap Size 450。场景原始序列化值仍未改（避免保存用户场景其他改动）。
- 只改 AOITest 本轮自研代码，未动 Project3D/Stars-X/Vendor，未创建新 Unity 工程。
