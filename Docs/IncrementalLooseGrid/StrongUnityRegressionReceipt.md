# 强子｜正式 Unity 双回归独立核证（2026-12-21 23:41 +08:00）

## 实际证据
- Mac Unity 2022.3.62f3c1 / Metal，独占现有Editor由狗子串行执行，无新进程。
- 核心报告 `Artifacts/IncrementalLooseGridRegression-20261222/UnityRegression.txt`，mtime 23:40:28，UTC 15:40:27.9843840Z；SHA256 c5b8910faf98091228fb3b0f13b446be9e71ae5ca86c4aa42591fa4f3a1db2bd。8组 PASS，118343断言、1843查询、seed89137。
- 集成报告 `Artifacts/IncrementalLooseGridRegression-20261222/UnityIntegrationRegression.txt`，mtime 23:40:30，UTC15:40:30.1479010Z；SHA256 a0381bfbe949e156b36c3d3b7a32ff547732ef07df22c29f30a6df1630367e33。15/15 PASS。
- 代码当前SHA：IncrementalLooseGridCandidate.cs 91ddea2cdfed5591dd9a8be831d9607914a65a812418217818576b1dd8f334e1；AoiLooseGridRegression.cs 75a8aa96f6e2e0dc509158549ef5f9a66f0996c64d7ba9bfcde9e157766a0d61；AoiLooseGridIntegrationRegression.cs 07305c9dbd153fa616ac24d777f915e5061c30ce605570991b1f5ad0f4235349。与冻结一致。
- 持久调度状态 `Artifacts/IncrementalLooseGridBenchmark-20261222/SuiteStatus.txt` 在23:40:30切到RUNNING benchmark；源码 AdvanceIntegration 只有新鲜terminal PASS才退出PlayMode并进 restore，StartBenchmarkWhenReady 等待非 PlayMode/非编译/非导入。23:41观察Status groups=47/141 RUNNING，性能尚未终态。标准Editor.log此次mtime为23:12，未找到本轮新增日志；不把旧日志冒充当前证据。

## 核证范围
核心回归源码为8个方法段（行27–34，统计见报告），覆盖无dirty零事件扫描、合并单slot、多次位置变化与远端瞬移、generation/墓碑、Fat内抖动零membership与实际三维Bounds精筛、跨格去重/负坐标/粗层/超大对象及退化宽查询、技能同身份72次同层波动零重挂、8轮跨粗细阈值及超大原地降层、纯Y缩小不降XZ、强制epoch回绕与swap-back、600随机批次、旧快照O(N) discovery准确标记。
集成方法行157–170列出14步骤，加OnDestroy解绑第15步（行207）；验证静止及无motion/lifecycle下外部move/resize，Update后late事件同帧刷新，真实Bounds无效输入和旧身份拒绝、未改变Revision；六旧算法原顺序/切换及外部更新，返回事件模式缓存同步，重建/销毁解绑。行466–520逐实体独立候选/真实frustumBounds缓存/中心区三态/租约数量、实际GameObject绑定中心与Renderer开关核对。不是通过测试自身ValidateQuery当oracle。
本轮不等于新增粗格默认/精确视锥模式验收，不证明Boss视觉模型高度或身体相交驱动表现租约，不是IL2CPP/手机或最终七算法性能数据。待Lei最终验收。
