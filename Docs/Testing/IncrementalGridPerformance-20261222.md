# 第七算法｜增量松散双层 XZ 网格统一性能测试

## 测试合同
不修改旧 MovingAoiBenchmark 与 LifecycleAoiBenchmark 数据；新实验独立使用 `Artifacts/IncrementalLooseGridBenchmark-20261222/`。当前为 Unity 2022.3.62f3c1 Editor 逻辑测试，不创建表现对象、不测试 GPU 像素。

持久调度入口：`AOITest/Run incremental grid suite`，或写入 `RunSuiteRequested.txt`。在同一现有 AOITest Editor 内，必须场景路径正确且干净；依次完成两项强子回归，其 PlayMode 结束自动退出，编辑态恢复且编译/导入空闲后进行性能基准。SessionState 保留调度阶段，防止 domain reload 重复发出请求。SuiteStatus 记录当前及终态，紧急中断、异常均不算通过。不开第二 Editor、不因切换或完成而重启、不覆盖用户场景。

## 对照方法
- 初始 17,689 逻辑实体，200m×200m、间距1.5m。随机源 seed=20261221、dt=1/30s，主运动率0/10/100%；死亡危险率0/.20 每活实体每秒、随机重生延迟0.5–2s。所有算法从同一默认 EntityCatalog 初始化，真实 EntityLifecycle.Advance 和 EntityMotion.AdvanceIncremental 产生 Changed 事件，重复时固定同 seed 与轨迹。
- 实际权威 Changed 事件写入复用 List；按槽、代次、角色、实际 Bounds 位模式和观察者坐标计算每 tick 的 FNV64 trace hash，对比同一场景条件的所有算法/重复/格宽，热身也校验。没有用新索引扫描全部快照模拟 dirty；其 QueueUpsert/QueueRemove/FlushDirty 使用同一真实事件。Index 时间包括 new Queue+Flush；旧算法在实际有事件时全量 Fill+Update，无事件时不重建。Source 含共同真实生命/移动/采集，E2E=Source+Index+Query+Mark+Classify+Lease。
- 真实候选 ID 与独立 alive && Bounds.Intersects 逐槽对照，重复/越界直接失败；分类与租约独立圆形距离判定。新算法额外断言 ActiveCount、LastDirtyCount、PendingCount、LastSnapshotScanned=0、RejectedEvents=0。算法层次、重索引次数、桶增删和活跃数逐帧实测记录。
- 特殊场景：单实体在AOI边界反复移动，随后跳远处，变更尺寸并移动观察者，细/粗/大实体层变化，再大幅缩回；必须实际出现大型索引，否则失败。旧算法与新算法使用同样真正 Bounds；当前 AOI 分类/租约仍以逻辑中心为准，不替代 Boss 真实画面验收。

## 样本
主对比 7算法×死亡关闭/开启×0/10/100%运动×3重复（轮换执行顺序）=126组；格宽4/16m（粗宽16/64，与主8/32m匹配）×3运动档=6组；专项七算法+新算法4/16m=9组，共141组。每组15热身、60测量，共10,575逻辑步、8,460 CSV样本。60样本的P99是样本最大值附近，不把单重复尾部作为稳定分位；主条件合计180样本同时保留每重复和汇总，不将不同条件混合。Unity Editor 每 update 最多8逻辑 tick 或已耗50ms即让步，以避免每 tick 都受后台窗口刷新率限制（单一tick过长不能被抢占）。固定模拟时间不是实际渲染帧率。

输出：`Status.txt`（本轮ID及141组终态）、`Samples.csv`（逐样本、trace、oracle、CPU各阶段、GC、事件及索引计数）、`Summary.txt`（组均值/P95/P99、min/max、top/bottom5）、`SuiteStatus.txt`（核心+集成+性能串行终态）。GC线程4KB校准未通过时全为NA，不能解释为0；本轮无每帧GC、真实渲染/显存或IL2CPP数据。

## 已通过的独立正确性回归
2026-12-21 23:40（UTC+8）现有Editor完成导入，无需重启。强子核心实机 118,343 assertions / 1,843 queries，600次随机批次，PASS；集成真实 AoiDemo 15/15 PASS（生命周期/表现入口与解绑等；无像素声称）。原始文件位于 `Artifacts/IncrementalLooseGridRegression-20261222/{UnityRegression,UnityIntegrationRegression}.txt`。新基准 RunID 20261221T154031053Z 行进中，结果以最终 Status 和独立审核为准。

## 最终实机结果（23:45）
SuiteStatus=PASS core + integration + benchmark；Run 20261221T154031053Z PASS 141/141组，8460条有效样本，全部10575步候选/zone/lease及共同trace检查通过。主对照每条件180样本；原始CSV与聚合见 Artifacts/IncrementalLooseGridBenchmark-20261222/IncrementalPerformanceReport.md、MetricSummary.csv、Summary.txt、Samples.csv、Status.txt 和 SuiteStatus.txt。GC校准失败，NA、不虚报。当前 Editor 未关闭或重启。第七算法在本轮10%移动、以及有死亡时0/10%移动平均Core最小；100%频繁移动场景并非最优。数据已交旺财，独立复算和阿飞终审待完成。
