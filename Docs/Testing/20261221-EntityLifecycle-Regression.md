# AOITest 随机生命周期独立回归方案｜强子 2026-12-21

```mermaid
flowchart LR
  A[固定种子+定时步] --> B[真实 EntityCatalog / EntityLifecycle]
  B --> C[生成 active mask 与 Bounds 快照]
  C --> D[逐一选择六种算法]
  D --> E[查询候选/分区]
  C --> F[按 alive/距离维护租约]
  F --> G[真实 Unity GameObject表现]
  B --> H[独立全量候选/租约/状态 oracle]
  H --> I{逐帧一致且旧代请求被拒}
  E --> I
  G --> I
  I --> J[带种子和失败上下文的报告]
```

最短调用链：TryDespawn / TryRespawn（旧 EntityId 拒绝）→ BuildActiveMask + BuildIndexBounds → SelectedAoi.Update / Query → CapsuleLeases.MoveDynamic → AoiPresentation.ApplyLeases / Publish → 读取实际候选与渲染绑定并核对。EntityLifecycle.Advance 驱动随机批次，不用测试自己的假随机器替代真实生命周期。固定 slot 的 long EntityId 是代次身份，不要求额外的 slot-generation 类型。

只增加 Editor/AOITest/AoiLifecycleRegression.cs、meta 与此文档。Editor 通过既有反射边界调用 internal 类型，不修改运行时代码可见性。继续使用已打开的 AOITest Editor，不另起 Unity，不保存用户场景。实际渲染检查为 GameObject backend；GPU/Pooled Mesh 非本独立用例的像素验收。使用统一圆形区保持六算法逻辑一致。用已知边界正好相交、内外抖动、远端跳转、死亡/空位、重复死亡/重生、同帧死亡重生、随机迟延恢复和旧 ID 请求覆盖关键分支。

独立 oracle：依据实体 alive/Bounds/中心位置直接全量求集合；不调用产品 ValidateQuery 或 ZoneAt 作真值。候选不得重复或包含死实体；分区应符合内半径、缓冲区；租约必须与 alive+创建半径完全一致，slot 唯一、保留者不搬、死者立即解绑、同帧代次变更必须重新绑定；只验证用户明确要求的逻辑/表现可见性，不以对象池是否回收内存推断正确。随机同seed同事件序列重演六次检查逐帧身份摘要和死亡/重生数量；测试结果须包含逐算法帧数、死/生次数、明确运行时间，失败需写第一处上下文。

状态：测试实现与生产契约并行准备，实际 Unity 待协调运行，未验证。
