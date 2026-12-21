# O2.Horizon WorldGrid（局部适配）
下拉项 Horizon WorldGrid (adapter only) 只对比原库 WorldGrid 的格坐标及圆形格查询。适配器自建 XZ 桶、覆盖对象包围盒各格，外接圆做保守粗筛，再用 3D AABB 精筛；大查询回退线扫，超大对象走独立精筛。它不是 StreamSetSolver，不测资源加载、分帧卸载、预测走廊、生命周期或 GPU。
固定版本 [9b94b4e](https://github.com/OxygenButBeta/O2.Horizon/tree/9b94b4eb532ba4c49a6da0f6071d96f43f283e0e)；上游原文只含 CellCoord/WorldGrid，MIT 见 Vendor/LICENSE.md。UpstreamSolverUnityEvidence.txt 来自先前隔离 Unity 的原生 Solver 测试（不是这个下拉适配器的运行证明）。当前 AOITest 适配器待统一运行验证。
