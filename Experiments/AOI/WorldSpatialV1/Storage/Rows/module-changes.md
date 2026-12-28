# A02 · 实现与本次返工说明

## 行为职责（未改语义）

- 连续热行：有效实体恒位于 `hotRows[0..Count)`；`Remove` 校验 world/session、槽世代、映射与 `hotRows[row] == handle` 后，只把尾部 Handle 搬到被删行并更新槽表映射，被删 Handle 的冷记录按稳定身份删除，不因尾换移动或复制；删除尾行不搬位，最后一项删除后 `Count == 0`。
- 冷热分离：热路径 `TryGetHot/TryGetHotAt/TryReadPose/Create/SetShape/Remove` 不读取冷字典；`TryGetCold` 才读冷记录并累计 `ColdShapeReads`。体型校验通过后写入冷记录；有效变化推进冷行 `ShapeVersion`，同值不推进，版本耗尽返回 `Conflict`。
- 权威姿态：存储不保存坐标副本；`TryReadPose` 经当前热行校验后直接读取 `ICommittedPoseReader`，拒绝返回其他 Owner 的结果。
- 失败清理：`Create` 失败回滚冷行、热行与计数；无效输入无副作用；`Remove` 重映射冲突前先 `AbortPending` 并返回 `Conflict`；`SetShape` 全量校验后再写入。
- 写入状态：`Create/Remove/SetShape` 成功返回 `WriteStatus.Queued`。

## 本次返工（对照 glm54-A02-review）

- 产品 `HotRow`、`ColdShapeRow` 与私有 `ColdRecord` 由位置 record 改为显式 record：构造参数与解构参数改 camelCase，公开/内部属性保持 PascalCase `get; init;`，编译器继续合成值相等与 `with`，并显式提供 `Deconstruct`。仓库内检索未发现对这三个类型使用 PascalCase 具名构造参数、解构绑定或 `with` 的调用点；属性名、类型名与值语义保持不变。
- 作者自测的 6 个 `private static readonly` 字段改为 camelCase（`world/boxSmall/boxLarge/sphere/capsule/allShapes`）；其中数组采用 `allShapes` 以避免与原有局部变量 `shapes` 重名。
- `DynamicRowStore` 补充风险注释并校正 `Create` 满容量失败说明；无行为语义改动。
- 补齐作者侧文档、哈希清单与原始自测/静态门禁日志；未修改独立测试源码、预期、基线或门禁。

## 重要风险（保留原语义，交集成方确认）

- **Queued 语义风险**：`Create/Remove/SetShape` 在调用内立即改写存储状态并返回 `WriteStatus.Queued`，不等待外层 Tick/发布。若集成者在正式事务提交前直接暴露存储，会出现“未 Tick 即可读”; 上层发布方必须在发布前保持这些写入不可见。注释已写明。
- **ShapeVersion 双来源风险**：`SetShape` 只递增冷行 `ShapeVersion`；`RealPose.ShapeVersion` 来自只读权威姿态视图，A02 不推进它。后续 A05/A16 若以 `RealPose.ShapeVersion` 判断几何缓存失效，变尺寸后可能继续使用旧形状；A03/A23/A24 集成方必须明确失效依据由哪一侧推进，不在本卡擅自修改契约。
- **失败清理边界**：`Remove` 在提交槽表时无 `Create` 式回滚保护（仅极端内存耗尽路径，未行为验证）；零尺寸 Box/球体半径 0 的有效性规则未在 A00 合同/分册找到出处（保守方向，不漏覆盖），见 `next-round.md`。

## 回退边界

停用本存储映射并在新事务中按权威生命周期重建行关联；已发 Handle 世代不回拨，旧世代/错世界/错会话柄拒绝，不静默重置身份。
