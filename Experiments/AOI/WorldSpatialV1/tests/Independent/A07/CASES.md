# A07 F04 分层交接独立验收用例说明

- 产品：`Experiments/AOI/WorldSpatialV1/Membership/LayerRouter/`（A07），依赖 A00 Contracts、A04 Static、A06 Delta；本独测只新增 `tests/Independent/A07`，不改产品、他人卡、Contracts 或作者自测。
- 方法：真实产品黑盒；`IndependentOracle.cs` 仅依据场景实体细格覆盖集合与 `LayerPolicy` 独立推导 Fine/Coarse/Large 路由、层键集合、粗格 FloorDiv、外包证明、版本/桶差量计数、桶成员和动静联合查询候选集合；不复制作者自测期望，不读取产品内部桶字段。
- 命令：`dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A07/Independent.csproj -c Release`

## 正向用例

- P01_StaticDynamicSameCellAndStaticReadOnly：静态包与动态 Fine/Coarse/Large 同格；静态混合桶与静态 Large 路径；动态 Apply/Remove/Query 前后静态版本、桶计数、Large 计数完全不变。
- P02_StaticDynamicSwapAndStableIdentity：静态与动态同格同时可见；移除静态后动态保留；移除动态后再引入新场景同 LocalId，旧 StaticKey 失效且新世代稳定身份不串。
- P03_ThresholdExactAndBothSides：Fine 上限恰等/超一；Coarse 上限恰等/超一；ratio=1 与 ratio=3；自测阈值 0 组合与倍率配置。
- P04_PolicyValidation：负上限、非正倍率、非法所有者、init 覆盖策略与有效 with/PascalCase 属性值。
- P05_FineCoarseLargeBidirectionalMigration：Fine→Coarse→Large→Coarse→Fine 每次迁移前后 Query 与 ReadCell 无误漏、无双驻留；迁移计数、差量增删、版本与当前唯一路径逐次核对。
- P06_FailureAtomicity：坏句柄 Apply/Remove、空覆盖、重复覆盖、新世代冲突 Apply/Remove、旧世代 Apply/Remove、异世界静态索引 Query、空静态索引参数；失败后版本/路由/桶/计数与写目标均原样，旧世代恢复规则正确。
- P07_NegativeCoordinatesAndLayerIsolation：正/负坐标细格与 Coarse 同整数格号层隔离；负坐标 FloorDiv（-1、-2→-1；-4、-5→-2）；Fine 实体不被同粗格的其他细格查询误带；Large 代表格与层号隔离。
- P08_LargeFarFromRepresentativeCell：4x4 覆盖的 Large 实体远离代表格 (0,0)，在远离角格与负坐标 bbox 两端均可查得，bbox 外不多报。
- P09_NoCoverageTruncation：100 细格完整提交后 FineCellCount=100、CoarseCellCount=16，不被阈值截断；无残留 Fine/Coarse 登记，远端角格可查，容量不足不写。
- P10_JointQueryIdentityDedup：重复关注格、多格同实体、三动态层与多场景同 LocalId 静态对象联合查询；按稳定身份去重，静态/动态两类分别计数；空关注格 Complete 0/0。
- P11_CapacityInsufficientNoWrite：动态不足、静态不足、双不足、零容量；Required 精确、Written=0、双缓冲逐元素未改、版本未变；恰满容量写入完整；零需求一侧可配零缓冲；海量正常容量保留尾部哨兵。
- P12_ReadCellCapacityAndLayerIsolation：单格读取不足原子拒绝、空缓冲、恰满、尾部未改、空桶 Complete 0/0；层键隔离。
- P13_LargeCoverageProofUpdate：Large 同路径覆盖证明更新后新旧包围位置查询正确，成员集未变时按 Unchanged 语义版本不变且旧位置不命中。

## 故障负控（实跑能红并命中指定断言）

- N01_DuplicateDynamicCandidateCaught → 断言 `A07-F04-DEDUP-DYNAMIC`
- N02_LargeOmissionCaught → 断言 `A07-F04-LARGE-NOMISS`
- N03_CapacityPartialWriteCaught → 断言 `A07-F04-CAPACITY-NO-WRITE`（同时验证非零 Written 与缓冲被改两种注入）
- N04_LayerCollisionCaught → 断言 `A07-F04-LAYER-ISOLATION`
- N05_ThresholdBoundaryShiftCaught → 断言 `A07-F04-THRESHOLD-EXACT`
- N06_IncompleteCoverageTruncationCaught → 断言 `A07-F04-INCOMPLETE-COVERAGE`
- N07_FailureAtomicityMutationCaught → 断言 `A07-F04-FAILURE-ATOMIC`

每个负控把篡改结果送入正控使用的同一断言函数，要求抛出 `A07AssertionException` 且 `AssertionId` 精确等于指定断言；日志打印 `RED_HIT assertion=...`。
