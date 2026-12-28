# A02 · 交接与后续

## 独立测试交接（需后续非作者独测）

- 复跑 `Experiments/AOI/WorldSpatialV1/tests/Independent/A02` 的原独立用例（不改预期），按新作者提交的产品哈希更新 `binding.json`/`evidence/`，并补齐 7 个负控原始日志与独立 `RELEASE.sha256`；作者未改独测目录。
- 7 个负控：forget-tail-remap、drop-tail-cold、dense-hole、pose-mirror、hot-reads-cold、resize-no-version、stale-handle-alias。

## 集成前需确认

- **Queued**：`Create/Remove/SetShape` 立即提交内存状态但返回 `Queued`；A18/A23/A24 公共宿主必须在发布前保持写入不可见，或由上层事务协调。
- **ShapeVersion**：冷行 `ShapeVersion` 与权威 `RealPose.ShapeVersion` 未同步；A03/A23 需明确几何/精判失效以哪一侧为准及谁推进姿态侧版本。
- 零尺寸 Box/零半径 Sphere 的有效性规则缺少合同/设计出处；`Remove` 提交异常无回滚保护；两 `DynamicRowStore` 同时使用同一业务 ID 未在 A02 层覆盖。
- 主线程在整卡独立测试与评审完成后再更新 `feature-checklist.json`，作者不提前标记完成。

## 回退

停用本存储映射并在新事务中按权威生命周期重建关联，不回拨已发 Handle 世代；集成失败时保持旧路径，不覆盖其他卡。
