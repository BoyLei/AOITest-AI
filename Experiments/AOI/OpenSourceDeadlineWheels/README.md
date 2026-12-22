# AOI 研究模块：外部整数时钟时间轮
本次仅引入 [FishMMO TimerWheel](https://github.com/jimdroberts/FishMMO/blob/1155a0dee2f99be82fb358628c88f1bb4c280577/FishMMO-Unity/Assets/FishMMO/Core/Runtime/Systems/TimerWheel.cs) 及独立安全适配。它只存预约，不生成位置、不计算 P/A/G，不改 AOI 路由或默认算法，也不需 Unity、网络线程或墙钟。尚未接入 T200，不能把单模块吞吐当成游戏帧收益。

### 独立调用
```csharp
var wheel = new AOITest.Research.Scheduling.LogicalDeadlineWheel(17689);
var batch = new AOITest.Research.Scheduling.LogicalDeadlineWheel.DueItem[256];
wheel.TrySchedule(slot: 8, generation: 1, due: 6, out var ticket);
wheel.AdvanceTo(6); // 只收集，不调用游戏逻辑
bool more;
do {
    int count = wheel.DrainDue(batch, 0, batch.Length, out more);
    // 只消费前 count 个。游戏应按真实状态及本帧事务决定是否重新签约。
} while (more);
```
60Hz 的第12帧是200ms。例如先约 f6，若 f6 的真实状态和合法运动源覆盖到 f18，才约f18；f12不自动补一次。生产端缺样本、Abort及真实越界处理不由轮替代。代码仅需 upstream/FishMMO/TimerWheel.cs 及 module/LogicalDeadlineWheel.cs，随附原MIT许可。

### 复跑
- 独立适配：`dotnet run -c Release --project facade-test/Facade.csproj`。测试工具用.NET 10；产品另过C#7.3 + .NET Standard 2.0参考程序集编译。按本轮要求不运行Mac/Unity/IL2CPP。
- 四库对照（可选）：`python3 bench/fetch_upstream.py`，`dotnet build WheelBench.csproj -c Release -p:DefineConstants=FANCY --configfile NuGet.Config`。fetch仅逐项验证仓库内已归档的对照源码/许可，缺失时恢复，验证Git blob；不作为产品依赖。
- 运行 `dotnet bin/Release/net10.0/WheelBench.dll test fish`，另三项为 mark / celerity / fancy。Linux正式计时 `DOTNET_EXE=$(command -v dotnet) BENCH_CPU=0 python3 bench/run.py`；`python3 bench/summarize.py`。按机器选可用核，复测在独立副本以保留原始CSV。

四库都以最小原始源码及各自根 MIT 许可归档在 upstream/；只引入 Fish 的独立适配，竞争库不作为生产依赖。仓库更新时间、测试 commit 与时间轮文件的实际更新时间见 review/stars-and-dates.json。
