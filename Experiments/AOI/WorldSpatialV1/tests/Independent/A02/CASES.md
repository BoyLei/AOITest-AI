# A02 / F05 — 独立功能预言机与负控映射

## 最短调用链与职责

`Independent.csproj` → `Program.Main` → `Subject`（薄适配，包裹真实 `DynamicRowStore` 并在负控窗口注入故障）→ `DynamicRowStore`（产品）→ `ICommittedPoseReader` 权威姿态视图与 `EntityHandleStore` → JSONL 断言与退出码（0 通过，3 失败，64 参数错误）。

- `Program`：独立外部真值——按密集行顺序维护 `List<EntityHandle>`、按稳定 Handle 维护 `ColdShapeRow` 与业务 ID 映射、`PoseBook` 唯一权威姿态与读取计数；不调用产品自测、不复制产品算法。
- `Subject`：正常档全部转发真实产品；负控档仅在指定断言窗口注入一个明确缺口，用于证明本预言机能检出该类缺陷。负控不是产品变体，也不是对产品打补丁。

## 外部真值与边界

1. 构造边界：空/零世界、零会话、空姿态视图、负初始容量、零代次上限均拒绝；NaN/Infinity、负尺寸、负半径、Capsule 高度小于两倍半径、未知 ShapeKind 的创建均返回 default 且不产生读或状态变化。
2. 身份与密集行：四个业务 ID 101–104 创建后按 [a,b,c,d] 连续占行 0–3；重复活体 ID 拒绝且原身份不变；`TryGetHot` 与 `TryGetHotAt` 双向一致，`TryFindById` 与稳定 Handle 一致；`[0, Count)` 末端哨兵与负下标拒绝。
3. 中间项移除：删除 b(行1) 后尾行 d 由 3 补位到 1，a 仍在 0、c 仍在 2；旧柄 b 的热/冷/姿态/业务 ID 查找、二次删除与变尺寸全部拒绝；尾补前后冷读计数不变，尾项冷体型 LargeBox/版本1 与权威姿态均保持。
4. 头/尾/末项移除：依次删 a、d、c，每步尾补只改行关联，冷配置与姿态随稳定身份保留，最后 Count=0 且无残余行。
5. 连续创建与变尺寸：初始容量 1 迫使多次扩容；48 次连续创建后逐行全量核对；6 步头/中/尾模式删除逐行全量核对；80 步种子 715041 的创建/删除/变尺寸混合 churn 每步紧凑核对顺序、反向定位、业务 ID、冷配置、权威姿态与冷读增量恰等于存活数（即热操作零冷读）；尾后追加复核。
6. 变尺寸与旧柄：SetShape 使形状版本 1→2，同形状不升版，非法尺寸不改版本，热行下标与权威姿态不变；注销后同业务 ID 复生取得新代柄，旧柄读写删全拒且不污染新人；伪造代次、错世界、错会话、default 柄全拒；代次上限 1 时槽位退休不回绕。
7. 冷热隔离：`TryGetHot`、`TryGetHotAt`、`TryFindById`、`TryReadPose`、Create、SetShape、Remove 均不增加 `ColdShapeReads`；只有显式 `TryGetCold` 成功每次 +1，失败不计数；权威 `PoseBook.Move` 后经 `TryReadPose` 立即读到新坐标且冷读不增加；检查 `HotRow`/`ColdShapeRow` 结构不含 `Position`/`RealPose` 字段。

## 负控映射（必须命中指定红项且退出码 3）

| 故障注入 | 指定失败断言 | 注入位置 |
| --- | --- | --- |
| forget-tail-remap | `tail.remap.handle` | 中项删除后尾行仍报旧密集下标 |
| drop-tail-cold | `tail.remap.cold` | 尾补后丢失尾项冷体型关联 |
| dense-hole | `middle.remove.count` | 删除留下密集空洞，Count 虚高 |
| pose-mirror | `authoritative.liveUpdate` | 返回首次读取的坐标副本而非权威姿态 |
| hot-reads-cold | `isolation.afterHotRead` | 普通热读触发冷区读取 |
| resize-no-version | `resize.version` | 变尺寸后形状版本不递增 |
| stale-handle-alias | `oldHandle.reject` | 旧代柄别名到同业务 ID 新实体 |

证据：`evidence/assertions.jsonl.gz`（正常档全部 2861 条真实 JSONL）、`evidence/negative.json`（各负控真实退出码/断言数/红项）、`evidence/receipt.json`、`evidence/source.sha256`、`evidence/style-gate.txt`。`binding.json` 与 `SUITE.sha256` 锁定产品、契约与套件版本。未做 Unity、性能或云端测量。
