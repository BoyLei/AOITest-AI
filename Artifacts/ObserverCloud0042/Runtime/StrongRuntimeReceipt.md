# 强子 Runtime 冻结接入独立云端验收
2026-12-22，Linux .NET10/C#9，使用实际CameraBucketInterest两文件、SelectedAoi、index两个文件、AoiGridObserver、AoiObserverHistory，以及实际基线EntityData.cs（SHA47ea8b1e44ee3a97430c7d18dc667749e30e40be51f1c41fb588b10d9b50b6e4）。AoiRegistry最小替身只注册真实IncrementalLooseGridCandidate；AoiDemo只替代Bins/Elapsed；正交Camera、Transform、GeometryUtility、Bounds为数学托管替身，无真实Unity引擎。十源码与彪子最终Source-SHA256清单运行前后均匹配；其中本测试只编入7个新源+EntityData，非运行AoiDemo/ObserverHistory/UI三文件。

## 结果
`RuntimeFrozen.txt` SHA f9b7707a126453d6bc40994ec3395449f76f1280985ffb14726001034d372878：**PASS assertions=4,393,798 runtimeFrames=964**。3固定seed(72943,41081,1729)×320随机帧+4定向帧，900逻辑实体。测试RuntimeOracle.cs SHA 07f17279eb0b6c431468197d93cb3d72294a9b84f5b1f9b4e7b27f530d7a017a，StyleGate 1/1零违规。

## 验证
- 同实际索引和目录下003全量Evaluate+RefreshExact与004.2增量EvaluateIncremental对照；每帧核对Inside、Preview、Desired集合、Changed集合、每槽Zone/IsDesired/IsVisible/IntersectsFrustum。独立前帧状态计算Changed，限定最终每槽一次净变化；超容量Desired次序核对实际旧path及独立按Body到camera距离、slot打破相等，不超容量仅核集合（未规定顺序）。
- 随机位置、高度、尺寸、死亡和同槽重生，多次Flush Events，旧代setter拒绝；相机位置、Yaw、正交size、margin、capacity、精确粗模式开关；反复003↔004复用同一CameraBucketInterest，不清空表现基线。
- Prefetch仅模拟元数据：逐帧限制新增预算/缓存容量，反射核缓存每项当前Alive、生成身份及Preview区带；不同算法内部迭代顺序不要求预取相同实体名单。
- 定向Yaw：相机位置不变，旋转0→.15rad，不跨量化格，History.BucketScans=0、Changed=0，精确重新测试全部Inside，角边小实体精确资格true→false。随后该槽死亡/重生回远处，旧精确资格清除。
- 最终新增EndIncrementalEvaluation在每次回切时显式调用：ExactReady=false、IntersectsFrustum=false；Inside/Preview/Desired顺序和每槽原区带全部保留。随后003 Evaluate不发伪变化，与独立净变化一致。
- 初版测试4,345,097/960 PASS、定向加强初版4,363,130/964 PASS；最终冻结扩大End状态断言至4,393,798，无历史失败或放宽。

## 尚未覆盖
数学Camera只验证正交俯视及Yaw，真实Unity相机投影、近远面和渲染、真实AoiDemo MonoBehaviour Update/LateUpdate、手动Unity界面、资源加载/租约实例、GPU像素与CPU/GC性能不是本次结论。主AoiDemo三个文件SHA虽然核对，但未纳入实际编译；必须另行调度及Unity实机验收。
