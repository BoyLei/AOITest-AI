# A17 独立验收：区带事件到表现的边界（O01-Sink）

本套用例不引用产品空间/预测/观察者函数，不修改产品源码；真值先于接口固定。

## 外部真值与边界

- 真值来源：`Docs/WorldSpatialV1/architecture.md` §2/§5/§6、`plan/test-design.md` O01、`plan/C2.md` A17、`Contracts/CONTRACT.md`；`ReferenceOracle.cs` 保存按观察者 V/U 独立分类的手算黄金净转换表（9 条，版本 10–18，A/B 两观察者，Boss 稳定柄）。
- 固定边界：无 GameObject 的记录端收到与参考逐条相同的净转换；同版本重复发布、旧版本、空批次推进水位幂等；非法观察者/实体/跨世界柄/未知区带/负版本整批拒绝且不交付、不推进水位；借用跨度只在调用期有效；异步资源失败与隐藏不反写 G、不反推服务器订阅；本轮不建设真实资源加载；关闭新表现适配时保留无副作用事件消费者。
- 最短调用链：`FakeHostPublisher.Publish` → `Subject.OnZoneBatch` → `ZonePresentationBoundary.OnZoneBatch` → `ZoneTransitionRecorder` / `AuditConsumer` / `FailingResourceConsumer`；只输出 `ZoneTransition` 值副本。

## 命令与结果

- 正常臂：`dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A17/Independent.csproj -c Release`，退出码 0，158 条断言，0 失败。
- 负控臂：`dotnet run --project ... -c Release --no-build -- <fault>`，退出码 3，逐臂命中对应预期红项并触发 `negativeControl.<fault>.triggered`；原始 JSONL 在 `evidence/`。

| 负控 | 预期红项 | 注入行为（测试侧） |
| --- | --- | --- |
| drop-event | O01.AB.goldenStream.count | 每批丢弃首条净变化 |
| swap-zone | O01.AB.goldenStream.item0 | 交换 Old/New |
| emit-equal | noOp.batch | 同态行改发净通知 |
| ignore-idempotence | idempotent.replay | 同版本重放换号重发 |
| ignore-validation | invalid.crossWorld | 越过整批校验 |
| partial-delivery | invalid.noPartial | 先交付合法前缀再抛异常 |
| write-back-g | sink.noGWriteBack | 资源失败后改写宿主 G |
| reverse-subscribe | sink.noReverseSubscription | 资源失败后反推服务器订阅 |
| stale-generation | generation.distinct.item0 | 改写实体世代重指 |
| ignore-observer-watermark | watermark.observerIsolated | 丢弃观察者 B 水位 |

## 未验证项

- 仅覆盖 A17 单向事件边界；未建设真实资源加载、Unity 表现对象、精确裁剪、服务器协议或真实世界事务（属其他卡）。
- `borrowed.independent` 为正向断言：通过调用后覆写调用方缓冲检验值副本独立性；因事件为值类型，未构造“边界保留输入跨度引用”的负控变体。
