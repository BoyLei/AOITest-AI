# A20 独立测试｜帧级内存复用与满容量回退（O04）

依据 `Docs/WorldSpatialV1/design/29.md`、`Docs/WorldSpatialV1/plan/C2.md`（A20）、`Docs/WorldSpatialV1/plan/test-design.md`（O04）、`Experiments/AOI/WorldSpatialV1/Contracts/CONTRACT.md` 与产品公开源码独立设计；未复用作者自测 `ScratchBuffers/SelfTest/Program.cs`。

## 最短调用链与职责

`ScratchBufferPool<T>(prewarm, initialCapacity)` 预热 prewarm 个 `Free` 缓冲；`Rent()` 选首个 `Free`，若全非 `Free` 则 `CreateFallback()` 新建独立缓冲，绝不抢占已发布帧；`BeginLease(++token)` 清空 `used` 并置 `Writing`；`Append` 在 `EnsureCapacity` 不足时以新数组扩容并 `Array.Copy` 保序；`Seal()` 置 `Published`；`Items`/`CopyTo` 只暴露 `[0, Used)` 并按每次调用累加 `TotalRead`；`Release()` 清空有效项及引用并置 `Free`。

## 独立真值

- 每批预期内容由独立算术序列 `baseValue + i` 生成，与产品内部存储无任何共享；逐项核对长度、顺序、无旧世界脏尾。
- 独立累计 `TotalWritten`、`TotalRead`（每次 `Items` 或成功 `CopyTo` 计 `Used`）、`RentCount`、`ReleaseCount`、`ReuseCount`、`FallbackCreatedCount`、`ExpansionCount`、`FreeBufferCount`、`ActiveLeaseCount`。
- 热路径分配由 `GC.GetAllocatedBytesForCurrentThread()` 在预热后的重复帧区间测差，并同时核对 `GC.CollectionCount(0/1/2)` 与独立校验和；GC 次数不等于分配字节。

## 用例与结果

|编号|独立断言|负控 / 红控|
|---|---|---|
|T01|固定预热 2×8；容量−1（7）、恰满（8）、+1（9，扩容 1 次）、扩容后下一批（3）；`Used` 与 `Items.Length` 而非 `Capacity` 可见；宽目标不写容量空尾|短目标 `ArgumentException` 且目标不变、`TotalRead` 不变；`Append` 不得截断|
|T02|两帧同时 `Published` 时第三次 `Rent` 建独立回退缓冲（引用不相同、原两帧内容不变）；释放后才复用原缓冲|已封存/已释放/默认借据写入与读视图抛 `InvalidOperationException`；过期 `Release` 返回 `false`|
|T03|引用类型旧世界 8 项释放后弱引用全部回收；下一批仅 3 项且不含旧值|旧世界引用保活或脏尾即红|
|T04a/b|主线程 272 帧、两个独立工作线程各 136 帧，每帧 `Rent→Append×12/8→Seal→Items→CopyTo→Release`，每线程独立分配 0 字节且校验和等于独立真值|不可观测分配视为未验证；故意每帧分配见 T07|
|T05|初始化 184 B、扩容 144 B 单列；扩容后稳定批 0 字节，扩容计数不再增长|初始化/扩容计入热路径即红|
|T06|构造参数越界、`default` 借据、短目标、二次释放与释放后访问|负控 12 项|
|T07|自进程 `--red-control` 故意每帧分配，实测非零退出码 1|证明分配门禁可跑红|

## 证据与边界

- 脱敏证据：`evidence/receipt.json`、`evidence/trace.jsonl`、`evidence/run.log`；仅含相对路径与产品/套件 SHA-256。
- 实跑：`dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A20/Independent.csproj -c Release`，退出码 0，76 断言通过、0 失败、首个错误 none。
- 未验证：Unity Profiler、完整 AOI 世界或 A22 云端性能均不在 A20 单卡范围；本测试证明的是该独立缓冲池热路径的分配与容量语义，不声称全局零 GC。
