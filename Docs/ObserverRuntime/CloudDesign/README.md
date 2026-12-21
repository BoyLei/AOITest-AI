# AOI 架构与逐章交接
基线：AOITest-AI e406561。现有相机粗精模式已实机验证；下述双层历史为独立云端新方案，004.2可选运行接入已云端完成，尚未合入Mac真实Unity；保持003默认、未替换正式资源流程。
- [版本演进 001–004](VersionHistory.md)
- [01 统一适配与胶水层](01-AdapterLayer.md)：先理解框架适配器和公共契约。
- [02 双层观察状态增量](02-IncrementalObserverState.md)：观察格进入/离开与格成员增删的合并历史。

- [实际Runtime接入与安全切换](RuntimeIntegrationPlan.md)
- [真实Unity验收计划](RuntimeValidationPlan.md)
- [后续真实Bounds与空间dirty分离](FutureBodyDirtySeparation.md)
