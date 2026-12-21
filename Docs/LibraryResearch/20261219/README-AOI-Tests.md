# AOI 空间索引隔离测试｜2026-12-19
仅合成点与相机，不引入 Project3D 的任何数据或代码。用 /Users/dl/.unity/bin/unity run 同目录、Editor 2022.3.62f3c1，调用 AoiCameraBench.Run。代码在 Assets/Editor。原始库及许可在 Assets/ThirdParty。
- NetOctree e07fc3049d6fc，BSD-2-Clause：云端 .NET 52/52，Mac Unity 52/52。原库的点半径粗筛与全量真值相符；外层相机、去抖及观察域使命各自管理。
- UnityOctree bbc473571c8a，BSD-2-Clause：云端替身 .NET 52/52，Mac Unity 52/52。仅验证原始 PointOctree，不涵盖 BoundsOctree/Ray。
- SpaceHash2 37ed62d9d829，MIT-ZARYA：云端原库 .NET 52/52；附加语言条件，不引入本机隔离验证，不宣称 Unity 可用。
- 800 点合成轨迹：原始索引返回的候选逐帧与线性扫描一致；单阈值 7 次切换、外层双阈值 3 次；原地旋转和自由位移有正确切换；副观察域独立。
- 真实 Camera/GeometryUtility 另做 4 组检查验证视锥平移、旋转和预览隔离。不含图形渲染、FPS、IL2CPP、资源/特效接线。
- 首次启动因为沙箱限制了既有许可证 IPC 而在编译前退出；第二次在已获批的局部授权下使用既有许可证，脚本 exit 0，许可证未变更。
- 结果 AOI-Camera-Candidate-Results.txt，日志 Unity-Camera-Candidate-Run2.log。

## 后续独立运行
- Horizon 固定 9b94b4eb532b 的无 Addressables Solver：Mac Unity 21/21；地块进入/保留范围加调用者的历史保持，才能形成滞回。双 source 输出并集，非每相机独立集合。脚本 Assets/Editor/HorizonCameraProbe.cs，结果 AOI-Horizon-Solver-Results.txt。
- FishNet DistanceCondition、Mirror Grid2D、Mirage NetworkProximityChecker：Mac Unity 联合 14/14，固定上游 blob，真实 GameObject.Transform、模拟网络外壳，未起实际服务网络。三者都不读相机角度，FishNet 0 次、Mirror 与 Mirage 各 5 次贴边反复切换。脚本 Assets/Editor/NetworkAoiComparison，结果 AOI-Network-Library-Results.txt。
- Vision 固定 a4432d4，MIT 1.2.1：Mac 真 PlayMode / Apple M1 Pro Metal 使用两台 Camera 和两个 CullingGroupProxy，阶段 4/4：锁定、原地旋转、远点第二相机、关闭预览。双相机各自 onPostRender 和 OnStateChanged 计数落盘。停用相机后查询的旧遮罩保留并不代表仍在渲染，因此消费层关闭时应明确清除其可见状态。未验滞回、内存、性能、流式或生产 SRP。上游 NUnit 测试比对保存在 ArchivedUpstreamTests，本次未编译；Vision Runtime 原样。结果 AOI-Vision-Results.txt。
- NativeTrees：本机已缓存 Burst 1.8.21/Collections 1.2.4，不含候选锁定版所需 Burst 1.6.6/Collections 1.4.0，未安装或强用不匹配的版本，未验。
