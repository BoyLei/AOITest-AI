# A02 · 动态密集热行与冷形状

- 依赖：A00 公共契约与 A01 `Storage/Handles`；工作树基线 `9ceee66ec53c304fb6e45ad45be6877b451c1902`。
- 范围：仅 `Experiments/AOI/WorldSpatialV1/Storage/Rows`，实现 C2 A02（对应 02,04）连续热行尾交换、冷体型分离、失败清理与只读视图。
- 本次返工目标：修复产品 record 与作者自测命名以通过 CSharpGate 14.0；保留 PascalCase `init` 属性、值语义、`Deconstruct` 与 `with`；补齐作者侧流程文档、哈希与自测/静态门禁日志。不改变行为语义、不改独立测试、不改公共契约。
- 不包含：真实网格/观察者/调度/表现接线、Unity/PlayMode、性能或 GC 分配测量。

## 最短调用链

`Create/Remove/SetShape` → 校验稳定 Handle/世界/会话/世代 → 维护连续 `hotRows` 与独立 `coldRows`（中项删除由尾行补位，仅改映射不读冷配置）；`TryGetHot/TryGetHotAt/TryReadPose/TryGetCold` → 只读结果视图，权威坐标经 `ICommittedPoseReader` 直接读取，不在存储内复制坐标。

## 验收

- 作者侧 Release 自测与实际静态门禁均退出 0，原始输出见 `evidence/author.stdout` 与 `evidence/static-gate.txt`。
- 非作者独测与评审由后续独立执行席对同一修订重新运行并绑定新产品哈希。
