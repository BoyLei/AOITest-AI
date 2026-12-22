# T200 r2：200ms 客户端表现预测（独立研究开关，非默认）

[完整设计、流程图、边界例子和实测解释](../../../Docs/AOI-Research/T200-r2/Design.md) · [实现源码](Prediction/) · [功能与性能证据](Verification/README.md) · [按阶段对照](Verification/performance/report/REPORT.md)。200ms 是方案；50ms 只代表旧模拟输入/无完整承诺的历史对照，不是另一个正式方案。

**可复现结论。** Linux .NET 10，17,689 个实体，所承诺的真实200ms匀速路线，优化关/开为 11.7878→5.6229ms/帧，P95 20.2671→14.9982。每臂960帧，两种子及镜像次序。不能外推至未接入真实表现驱动的 Unity，或将减少的空间入队当成没有实体发布工作。全部用例是研究代码，不改默认策略，未推入 Unity Assets。

## 怎么复验
从本目录运行。用 .NET 10 SDK、Python 3；性能重跑用 Linux 且提供 taskset。推荐干净副本，重跑会覆盖导出目录中的统计结果；如只要验已发布结果，不必重跑性能。
```sh
(cd Prediction && sha256sum -c ../Evidence/product.sha256)
python3 Verification/performance/analyze.py
python3 Verification/performance/analyze.py --small
CANDIDATE="$(pwd)"
dotnet build -c Release Verification/trace/Check.csproj -p:Candidate="$CANDIDATE" -o Verification/trace/bin/check
dotnet Verification/trace/bin/check/Check.dll N
dotnet Verification/trace/bin/check/Check.dll O handoff
dotnet build -c Release Verification/performance/Long.csproj -p:Candidate="$CANDIDATE" -o Verification/performance/bin/known
dotnet build -c Release Verification/performance/Short.csproj -p:Candidate="$CANDIDATE" -p:BenchFlags=REUSE%3BGROW -o Verification/performance/bin/unknown
python3 Verification/performance/run.py --small
# 正式合成压力：python3 Verification/performance/run.py（先在独立工作副本运行）
```
开发者六套：dotnet run -c Release --project 后分别指定 Checks/Builder.csproj、ActualTests/Actual.csproj、ExpandTests/Expand.csproj、PlanTests/Plan.csproj、OwnershipTests/Ownership.csproj、BoundaryTests/Boundary.csproj。冻结十源清单 SHA256 是 7e3740d2e56877cfc5decddf0a4448e91de1dbe228f8d1a5b823c28765adf1fc。
## 历史与发布边界
保留原始数值 CSV（两种负载 × 两种子 × 镜像，另有500实体小测）、采样顺序及环境说明、复算程序和结果、双观察者用例与曾失败的运行输出、两个历史源差异及十源哈希；早期失败版不是最终性能证据。History 对照 diff 中的父目录仅是版本标签。内部协调记录、私有资料空间地址、原构建机绝对路径、SDK、二进制、帐号及运行缓存不发布。开发端和独测原始归档 SHA256 分别为 ffe83ec1388c8c249fefc0b2c80f7e1fb587ad326329235940fd4ed7bffabec4、7a688f885dc52bb8500feea2051df4436d9963c4fdd87cf00ad4fd85a5d01c61。公开适用文本删除绝对路径；CSV与最终十源保持原字节。run.py 仅将预装 SDK 查找改成 PATH，参数和算法未动。
