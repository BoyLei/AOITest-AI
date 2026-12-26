# 实际验收
- Codex 预检 CURRENT 9a77784fced4850f；实际 CSharpGate 17 个新/改脚本 0 violations。
- Unity 2022.3.62f3c1 实际 Bee 引用 C#9 Runtime/Editor 两轮编译通过；Unity 实际程序集 17:22:56 重新编译。
- 强子：四适配器真实 Unity CoreModule 引用离线 6000/6000 ID oracle；阿彪：两 Octree 真实引用独立编译通过；阿福：29/29 统计断言、10,000 次 Add 0B .NET 预热分配；这些独立结果不代替真实 Unity 实测。
- Mac M1 Pro Metal 真实 Unity Editor：三轮，其中 100% 移动 3×6×180=3240，10% 6×180=1080，0% 6×180=1080，总 5400 采样帧；逐帧候选、租约、三态 oracle 全 PASS。每组预热30帧，不计入性能表。Full data: CombinedSamples.csv、MetricSummary.csv；原始 Run1-AllMoving、Run2-RepeatAll、MovingBenchmarkExtended.*。
- 各轮同 case 六后端相同截图 SHA256；View-100-0.png 是真实 Unity 相机截图，非 UI 截屏。
- Unity GC main-thread counter 校准不支持，记录 NA；Frame GC 为 Editor 全帧统计。无虚构零分配数据。
- 实际动态渲染验收仅 GameObject；GPU/Pooled Mesh 更新路径已实现但未单独做真机视觉回归。未修改其他项目。
- 17:27 项目实际 Unity Editor 23/23 参数回归通过，证据 ../ParameterAudit/UnityCameraAndParameterRegression.txt。包含三种 renderer 切换（静态 ParameterProbe）。
- 后续修复报告异常处理：真实 Unity 引用编译、17文件 CSharpGate 均通过、阿福独立静态复审 ACCEPT；不影响上述已经运行的数据，未在 Unity 实际注入I/O异常。
