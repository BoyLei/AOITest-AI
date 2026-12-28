# 选型与边界审核
截至本轮GitHub REST，仓库级star与进入比较的源 `commit / 文件最后变更（UTC）`，不是对该模块的独立热度：
- [FishMMO](https://github.com/jimdroberts/FishMMO)：120★，MIT，1155a0d / 2026-12-04。手动Advance(uint,List<int>)、预分配数组、整数owner原地重排。选取独立C#单文件。不把整个Unity项目当成依赖。
- [fancyhub/UnityLibs](https://github.com/fancyhub/UnityLibs)：51★，MIT，e1b0583 / 2026-05-16。Add/Cancel/Tick，原生最细轮恰等截止晚1tick，高层语义不同；测试适配奇数deadline/偶数now，错误输出Log shim，不改算法。逼近32位ID回绕时实测活项返回保留0。原包内LICENSE为空，以原仓库根MIT为准。静态节点池非跨线程隔离。
- [Celerity](https://github.com/marius-bughiu/Celerity)：8★，MIT，b83f066 / 2026-11-13。分层整型轮、带版本句柄，分散情况活动帧P95很优；Array.MaxLength、BitOperations、ThrowIfNull与语言版本意味着原模块非Unity 2022即插即用。
- [Mark Hammond](https://github.com/markhammond/timerwheel)：0★，MIT，942e320 / 2026-11-02。caller-driven Poll、带代次槽、位图、批次限额。原包明确net10.0及C#13 allows ref struct，不把现代.NET成功冒充Unity直连。
- [Akka.NET](https://github.com/akkadotnet/akka.net/blob/dev/src/core/Akka/Actor/Scheduler/HashedWheelTimerScheduler.cs) 5,093★ / [DotNetty](https://github.com/Azure/DotNetty/blob/dev/src/DotNetty.Common/Utilities/HashedWheelTimer.cs) 4,252★ / [Azure Cosmos](https://github.com/Azure/azure-cosmos-dotnet-v3/tree/master/Microsoft.Azure.Cosmos/src/TimerWheel) 798★：后台线程或真实计时器，不冒充手动模拟时钟。[BitFaster](https://github.com/bitfaster/BitFaster.Caching/blob/41b6b7855d7aba4b2e40711d90e59f92e7557d1c/BitFaster.Caching/Lfu/TimerWheel.cs) 607★：内部缓存驱逐 + 约1s最细层。上述仅筛选，未与手动轮混排。

**裸轮与安全适配的区别。** Fish直接用int槽不防前代取消。适配绑定对象实例、epoch、实体代次与预约序号；旧票/错误世界不能撤新票。同刻入队稳定；小跳按真实相同到期块反转修正原轮LIFO，大跳跨圈以(deadline,revision)无分配堆排序，有大量积压时O(k log k)。未来距离限有符号uint半圈以内，单调非负long；截至已过去或等Now的预约不进入异步轮。跨超大时跨度，先清出所有可能的活项再重新设定uint基时。超过容量、失效输入、无可用新revision返回失败且不吞旧约。只准宿主单写，非跨线程锁竞争方案。
    
**领取并非成功执行业务。** 未排完硬到期不许走到下一时刻，允许分批和对ready条目取消/替代；标记和验证过的业务状态不存于轮中。实际B的发布、缺输入和Flush/Abort的恢复需宿主按其合同处理。不声称已接入完整AOI。零热期托管分配也不是零常驻内存。

### 修复与独立复核
额外造出两个世界各自有活票、数值字段完全相同，交叉取消或改约均拒、两边正确兑现。通过加速故障注入发现极限epoch饱和时旧Dispose依赖Reset而抛错（原红日志与修前源码入review）。修为Dispose独立终止、Reset无法发新epoch时永久关闭本实例；同时验revision耗尽的失败改约不吞原票。独立静审回读源码 SHA256 425669c63e914cfb700390018bbf90ea4837ec65491c728325a0ef6d9ae7bcc1 并通过。