# T200/L1：源码、独立验收与性能证据

[设计、结果和决策](../../../Docs/AOI-Research/T200-L1/README.md) · [四路源码审查](../../../Docs/AOI-Research/T200-L1/Far-Movement/README.md)

1. `Product/` 是已核对的可读 22 项候选输入，另含其校验文件。`Capsule/` 中是独立性能门槛所需的相同原始源码 ZIP；不是另一个实现。`FunctionV2/reference` 是 r2 对照，不能用候选充当基线。
2. `FunctionV2/` 为独立功能测试；`PerfV2/` 为 Linux 串行五臂（R2/N/L/G/GL）与日志验证器。运行方法分别见[功能](FunctionV2/README.zh.md)和[性能](PerfV2/README.zh.md)。使用预装 .NET SDK 10.0.100、Python 3；不要把生成文件写入冻结清单。功能实物、外部审查签发及同批标识均须真实，不能凭几个哈希或手写回执启动性能。生命周期负控另需该功能 runner 中 OLD 钉住的五个旧文件，不得替换为当前 Product。发布缺口：重现旧版红例的 5 个旧输入只确认来自历史 Mac 工作副本；其中 3 个独有旧源没有可核实的云端副本或 GitHub 固定链接，故不附旧源，也不拿新版文件冒充。仅靠本公开快照不能重建历史 lifecycle 红控。所有参数以这两份冻结说明为准。
3. `Ordinary/` 包含原实验驱动、干预生成器及统计脚本，不编入产品。新的独立复现应复制到空临时目录。先完成正式运行使临时工作根含 `results/raw` 与 `results/build-candidate`（实际五臂运行的构建目录内有 Prediction、PerfMain.cs、Runner.csproj、GridStubs.cs、NuGet.Config）。把 Ordinary 的脚本复制到其并列子目录 `ord/`；由 `prepare.py` 复制各臂独立源码，之后 `run.py` 用原始逐帧审计当真值门槛，`analyze.py` 做汇总。配合 `fusion.py`、`deferred.py`、`crossover.py` 看各自干预和依赖；提前发布的负控是预期拒收而非优化。原始观测顺序、种子、频率、进程亲和与锁须保持；CSV 非空和语义一致才看耗时。
4. 独立重做 48 格校准时，照[校准复现](Ordinary/calibration/REPRO.md)建立临时工作根。另将 `Product/work/Prediction/` 完整复制到临时的 `calibration/src/Prediction/`；工程其余文件已在 `Ordinary/calibration/src/`。该研究锁定可用逻辑 CPU 8；若必须更改，请另标环境，勿与此表合并。原始证据不从仓库读取；自行执行会生成新的组次。
5. `Evidence/` 只保留可审阅的各档统计数据、归因和失败样例，没有公开私有功能回执、真实机器信息、个人路径、内部访问链接或巨量临时逐帧日志。本目录收录的源码均为本项目维护的候选/测试/诊断；与外部库的比较仅引用上游源码或官方文档，不新增或再分发第三方库源码。上游原许可证以各项目为准。本研究不更改本仓库已有的授权条款。

### 冻结及运行资料指纹（SHA256）

| 内容 | SHA256 |
|---|---|
| L1 设计 | 47d76b274f56edb82aae533632f306ff9dbcdb3c209166e9ade5b949bcb732d1 |
| 产品 ZIP / 22 项清单 | 53caefd07b3baec899e9c19b7babfb166318c7ddc8d697eae268b4b846c78000 / 04b941ebe5921cfe7fc8d089cbc9d8c497813f34a7c9ec91d31cabc73782ff78 |
| 功能工具 / 性能工具 | 152abfb7c1f8a7bda19fa922b11453a1a5d7e2802c63b2d73b174f2971ac71b2 / f548f7a26a82c6eb3e11c79d7cf573cce691378a9d85a3e4a2a5fae51d5c3a7a |
| 同批 Mac 三包证据 ZIP | 031df48d46cb7fe3f604567b9ec6889e46e8a539ae4470f2ceea831fa5e81614 |
| 五臂原始运行 ZIP | ea108d2745ae431dcc21a31073150b1a910d02e4bb9e2c749cf214d6e045d533 |
| 普通帧 112 组 | 63127cf82e71c4848ee49a2cc6529213d565f52ebd8af569665c90db91ddf59e |
| 延迟批处理 36 组 | 9a7ffce4c7bd7c9552a40b28c393d2ff780a2f312abd12712ca2b84c1233d206 |
| 同进程交叉 24 组 | ce777daf9eacae85a3978c0ee6cecff8c8e0cfab01cdc15f97186244792ca31c |
| 48 格 392 进程 | 6dca00d5585df8a600e2884eee02c48a3e8e082c41822857c57c4f4446d11106 |

从仓库根运行 `sha256sum -c Experiments/AOI/T200-L1/RELEASE.sha256` 可核对新增资料；该清单不含其自身和可变总索引。
