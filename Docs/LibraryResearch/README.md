# AOI 候选库调查索引

调查资料和真实 Unity 性能数据分开保存。下拉候选只有六项，包括两个自研基准和四种开源适配器；其他测试不参与同口径排名。

| 候选 | 状态 | 原始分析 |
| --- | --- | --- |
| FishNet | 隔离 Unity 网络逻辑验证；非渲染 AOI | [README](../../Assets/AOITest/TestFishNet/README.md) |
| GodotRust | 源码/API 静态；未运行 | [README](../../Assets/AOITest/TestGodotRust/README.md) |
| Horizon | Unity 下拉 / WorldGrid 子集适配 | [README](../../Assets/AOITest/TestHorizon/README.md) |
| Mirage | 隔离 Unity 网络逻辑验证；非渲染 AOI | [README](../../Assets/AOITest/TestMirage/README.md) |
| Mirror | Unity 下拉 / 原始 Grid2D 适配 | [README](../../Assets/AOITest/TestMirror/README.md) |
| NetOctree | Unity 下拉 / 点八叉树适配 | [README](../../Assets/AOITest/TestNetOctree/README.md) |
| Roost | API 静态核对；未获得源码及运行 | [README](../../Assets/AOITest/TestRoost/README.md) |
| SpaceHash2 | 原库已下载；云端 .NET 52/52；未接入 Unity；许可证附条件 | [README](../../Assets/AOITest/TestSpaceHash2/README.md) |
| UnityOctree | Unity 下拉 / 点八叉树适配 | [README](../../Assets/AOITest/TestUnityOctree/README.md) |
| Vision | Unity 实机相机诊断；非空间索引 | [README](../../Assets/AOITest/TestVision/README.md) |
| CloudwuAoi | Linux 测试；无明确许可证 | [README](../../Reference/TestCloudwuAoi/README.md) |
| KBEngine | 静态分析 | [README](../../Reference/TestKBEngine/README.md) |
| LegendsOfHeroes | 静态分析 | [README](../../Reference/TestLegendsOfHeroes/README.md) |
| Luanti | 静态分析 | [README](../../Reference/TestLuanti/README.md) |
| Nanoflann | Linux 原生验证；非 Unity | [README](../../Reference/TestNanoflann/README.md) |
| NativeTrees | 依赖版本阻塞 | [README](../../Reference/TestNativeTrees/README.md) |
| OrthoTree | Linux 原生验证；非 Unity | [README](../../Reference/TestOrthoTree/README.md) |
| UnityNetcodeEntities | Unity 版本阻塞 | [README](../../Reference/TestUnityNetcodeEntities/README.md) |

## 原始验证证据
- [2026-12-19 隔离验证说明与四份结果](20261219/README-AOI-Tests.md)
- [候选索引原始结果](20261219/AOI-Camera-Candidate-Results.txt)
- [Horizon 原始结果](20261219/AOI-Horizon-Solver-Results.txt)
- [网络库原始结果](20261219/AOI-Network-Library-Results.txt)
- [Vision 原始结果](20261219/AOI-Vision-Results.txt)
- [最终 Unity 动态对比报告](../../Artifacts/MovingAoiBenchmark-20261221/PerformanceReport.html)
- [完整原始及汇总数据](../../Artifacts/MovingAoiBenchmark-20261221/CombinedSamples.csv)；[统计](../../Artifacts/MovingAoiBenchmark-20261221/MetricSummary.csv)。

未验证候选不视作通过；原始库许可证保留。

- [SpaceHash2 完整原始源码](../../Reference/TestSpaceHash2/Upstream/)；[下载校验](../../Reference/TestSpaceHash2/DownloadVerification.md)。
