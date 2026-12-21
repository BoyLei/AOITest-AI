# 强子独立验收回执：粗格兴趣域与精确视锥

时间：2026-12-22 00:06（UTC+8），Unity 2022.3.62f3c1 / Metal，Mac M1 Pro。狗子在唯一已有Editor执行；强子独立查代码、原始测试及CSV并复算，未额外启动Unity。

## 1. 实际失败与修复

| 版本/证据 | 实际结果 |
| --- | --- |
| 首次失败报告 `UnityCameraBucketRegression-FirstFailure.txt`（SHA f03e92ca44c89829e0e44ff8534bb2a537e95b8162fe670cda411e7d3111a94a） | 核心粗查询40082断言、1006查询PASS；正交slot4错误，不能验收。 |
| 诊断失败报告 `UnityCameraBucketRegression-DiagnosticFailure.txt`（SHA 6329f6f2a8bb878194420b213db8370ed1c1980af94812c4ef6df8c961057dfe） | size6/aspect1、near1/far45；正交近远半幅均应6，实际旧CalculateFrustumCorners近.136674、远6.150342，误作透视。裁剪高度带后，X范围±2.743485而非±6.01；Preview12只能至±14.74349，漏掉槽4的-3细格。真实expected=Preview1、actual=Outside0。 |
| 修复产品 `Assets/AOITest/Core/CameraBucketInterest.cs`（SHA 4040259621b669ad5f1cb227b81e19b34fd801180d01acb44178a9a22c8ca9a7） | 以ViewportToWorldPoint构造近远面角点，再裁剪12条边；原有限高度带、XZ余量.01与粗查询语义不变。 |
| 修订独立测试 `Assets/Editor/AOITest/AoiCameraBucketRegression.cs`（SHA 5a4da55827fdb691f19db032d692990f38015cf4f2e59b1ab7d0ed0e8890ea73） | 使用标准正交size、透视depth*tan(FOV/2)、aspect及pose解析八角，叉积构造六个向内平面、支持点验证AABB；另与Unity真实ViewportToWorldPoint对照误差<.003m，正交近远面宽等于2*size*aspect。原三态/租约/预算/显隐断言没有放宽。 |

## 2. 最终真实专项

原始日志：`Artifacts/CameraBucketRegression-20261222/UnityCameraBucketRegression.txt`，SHA 1d018a0f8b21b6b61e2412d6f742dbf4b3dd642e3fb79442d549442bb58993b7，UTC 2026-12-21T16:06:06.0544010Z，末行PASS。

- 核心：40082独立断言，1006查询，固定seed72943。
- 相机集成：2828断言；初始正交、真实Bounds/高Y/Boss、Preview预取不实例化、容量及每帧创建限额、压力提前回收。
- GameObject/GPU indirect/pooled mesh分别24次粗精开关；GO验证Renderer.enabled与租赁对象所有权；另外两种验证实际slot texture上传值、材质模式与激活状态。三态、租赁身份、预取数量不变。
- 静止观察者同格微转Yaw能改变精确显示；Outside立即隐藏、保留后按时回收；Preview缓存清理；40度透视有限高度带。
- 实际AoiDemo默认粗模式及切换精确/粗模式、历史Outside实体死亡后地图状态清理。
- 上述专项通过的是相机计算和渲染授权/提交，不是逐像素GPU正确性测试，也不是发布版目标机测试。

## 3. 独立核对性能组与图像证据

`Artifacts/CameraBucketFrustumBenchmark-20261222/` RunID **20261221T160606272Z**，SuiteStatus为PASS regression and performance completed; restored EditMode; PASS groups=6/6 skipped=0。用CSV独立读取：

- 720条、720个唯一(renderer,precise,tick)，全部oracle PASS；每tick的六组lease_hash完全一致。
- 粗模式360帧plane_tests为0；精确模式360帧授权数全等exact_pass_oracle。粗模式每帧授权数高于精确真值（360/360），并非没有行为差异。
- 18张实际Camera.Render→ReadPixels PNG（每组tick 0/59/119）；按SHA仅3种唯一图像，各tick跨6组相同，不能将18张宣称为18种不同视觉结果。真实相机仍会裁切画面外对象，因此逻辑授权数量下降未必引起画面内像素变化；静态场景图像与授权断言可以互补，但没有逐实体/逐像素自动正确性oracle。
- GC线程计数校准失败，NA不是0；Camera.Render wall time不是GPU耗时。这里只验证固定相机路径、静态实体、17689逻辑实体及4096租约容量，不外推高动态或移动端。

**结论**：当前冻结版本的正交与透视缺陷修复、粗精切换、三后端授权与租约逻辑独立验收通过；性能原始结果可核证，项目全量性能/生产资源预热/真实业务集成及用户验收不属于该PASS。
