# R7-POS01 位置命令隔离试验

参考提交为 `e2258283c4e0276f3691814e7e0285dc6c6859be`。生产改动仅在 A24 的 `PublicAoiWorld.cs` 和 `PublicFacadeBatch.cs`。一个有序物理槽指向一条非位置命令，或指向连续缓冲区里的一个位置段。每段记录完整句柄、末坐标和逻辑次数。索引只在当批有效，扩容后按下标取值。Create 仍按物理槽数预留行，换计划、撤计划、形状和朝向等截断点不变。现有预检和提交仍按物理槽顺序处理。

## 复现

在两个独立检出目录分别运行。参考目录仅复制本测试目录的源码、项目与 NuGet 配置，保留参考版原有的 T04P01。试验版的 T04P01 先定位最后物理槽，再把修改后的装箱值写回位置数组并复取校验。两边断言相同，试验版额外校验槽类型和下标。以下命令从各自仓库根目录执行。

```bash
set -e
root=Experiments/AOI/WorldSpatialV1/tests/Independent
case_dir=$root/R7PositionSlots
for suite in T04P01 T04PrecisionLate R7PositionSlots
do
    dotnet build "$root/$suite/Independent.csproj" -c Release -m:2 -p:DefineConstants=C2_ATOMIC_TEST --configfile "$case_dir/NuGet.Config"
done
dotnet "$root/T04P01/bin/Release/net10.0/WorldSpatial.T04.P01.Independent.dll" all
dotnet "$root/T04PrecisionLate/bin/Release/net10.0/WorldSpatial.T04.PrecisionLate.dll"
dotnet "$case_dir/bin/Release/net10.0/Independent.dll" mixed
dotnet build "$case_dir/Independent.csproj" -c Release -m:2 --configfile "$case_dir/NuGet.Config"
dotnet "$case_dir/bin/Release/net10.0/Independent.dll" allocation
```

## 对照结果

Linux x86-64，SDK 10.0.405，运行时 10.0.16。前三组各自的标准输出在两版逐字节相同。

| 组别 | 核对结果 | 标准输出 SHA-256 |
|---|---|---|
| T04P01 all | 503 项，失败 0 | `820a8646dae182d7c6dc413df7b952b3555658a0f477666e7de225b32f24eb93` |
| T04PrecisionLate | 68 项，失败 0 | `81a91077aedc9f02e5a08309b1eb3d61c8e3fc58af5490a8e9b3d9c04521fa40` |
| mixed | 28 行一致 | `3c2c0346a3510c142cfaec750ca91cc66a48e4d1cebcd5c33204e5086776053c` |

- 打开和关闭预测均验证交错写、换计划及撤计划截断、10 次逻辑写后的姿态版本 6 和 4、同槽代际 1 到 2、Create 预留行 5。检查无效写、同刻与倒退、撤批、回调内重入和下一批净变化。
- 晚故障钩子在真实 `publishedStates` 安装后核对两次候选值和两次发布旧读，第二次写后抛出专用异常。回滚到 tick 0、版本 1、待提交 0、通知 0。按原顺序重提 tick 10，版本 2，姿态版本 3 和 2，计划修订 1，通知 1 次。
- `allocation` 在无诊断宏的 Release 构建中只对当前线程连续 4,353 次公开 `SetPosition` 取分配字节差。首批参考 1,214,960 B，试验 1,048,608 B。次批参考 67,848 B，试验 0 B。各批都在计数区间外追加首尾写，发布并逐项核验 4,353 个完整句柄、坐标及姿态版本。字节数仅是本环境观察值。

这个检查未计时，分配区间排除了 Tick、读取、回调和首尾追加写。清批后缓冲区保留峰值容量，非位置命令的物理槽变宽，读取位置段还需一次索引。完整工作负载的耗时、尾部和常驻内存仍需单独验证。未运行 Unity 或全量性能测试。
