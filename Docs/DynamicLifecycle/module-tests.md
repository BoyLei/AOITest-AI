# 随机死亡/重生模块测试证据

时间：2026-12-21 23:04（UTC+8）。责任人：狗子。本轮 **静态编译完成，真实 Unity 运行尚未开始**。

| 门禁 | 结果 | 可重查证据 |
|---|---|---|
| 新 benchmark 代码风格 | 2/2 文件、0违规 | 仅复制自有 Runtime/Editor 新文件至临时保留工程相对结构，范围化 CSharpStyleGate --fix 再检查，通过后回写原文件；不修改其他源 |
| Runtime C#9 编译 | exit 0，0 error / 0 warning | Artifacts/LifecycleAoiBenchmark-20261221/Compile/Runtime.txt、Assembly-CSharp.rsp，Unity 2022.3.62f3c1 Bee 原始引用，新增 Runtime 源，排除 Editor 目录，输出重定向至 Compile/ |
| Editor C#9 编译 | exit 0，0 error / 0 warning | 同目录 Editor.txt / Assembly-CSharp-Editor.rsp，使用上述生成的 runtime reference DLL；保留既有 Editor 源且新增测试 |
| 全工程 style gate | 35自研文件，3项既有格式差异，未通过全工程门禁 | AoiPerformanceStats.cs、EntityMotion.cs、AoiMovingBenchmarkEditor.cs；新文件没有违规，不使用全工程 --fix |
| 强子独立回归 | 未运行 | Artifacts/EntityLifecycleRegression-20261221/RunRequested.txt 在23:02创建；待消费。报告 LifecycleRegression.txt 尚无本轮内容 |
| 狗子新性能基准 | 未运行 | 菜单 AOITest/Run lifecycle benchmark，或 Artifacts/LifecycleAoiBenchmark-20261221/RunRequested.txt（目前故意未创建，防与回归重叠） |
| GPU / Pooled / UI 真实画面 | 未验证 | 不属于纯算法 benchmark；阿福与独立回归分开验收 |

## 计划样本
- 强子：6算法×93帧，包括边界/身份/死亡再生/随机80步/排空等、逐ID candidate/zone/lease 和实际 GameObject（细节以其测试源码及日志为准）。
- 狗子：同 seed 20261221，17,689实体固定槽，危险率 .20/s、重生延迟0.5–2 s、1/30步长、三档运动0/10/100%、六算法、batch/staged两模式共36组。每组30热身120计量，预期5,400 oracle（含热身），4,320 CSV计量行；共同事件明细、按tick event hash校验；P95/P99/均值/min/max/top5/bottom5、候选、zone、lease等。两种模式口径分别统计，阶段额外调用不可冒充生产批更新成本。详见 LifecycleBenchmark.md。

## 实机阻塞事实
2026-12-21 23:02–23:04，用户 Mac 文件可读写。系统核对已有两个 Unity 实例，其中 AOITest PID9642、Stars-X PID33471；未打开新 Unity，未退出或重启任何进程。现有 AOITest request 文件未被消费，Editor.log 末尾22:30:03、既有 Assembly-CSharp.dll 最后17:38:06。Computer Use 只定位 Stars-X 窗口，Dock 查找 -10005 超时；Unity CLI 当前不可用（本项目 Unity 2022，未装 Pipeline）。静态 Roslyn 的 DLL 不是 Editor 已加载程序集。未运行、无真实性能样本，不能给出通过、排名或宣称用户验收完成。等待用户切回现有 AOITest，再由阿飞协调单一串行测试。

## 恢复与实机进展（23:17）
Lei 明确授权舍弃仅当前 AOITest Editor 的无用未保存状态，保留工作树全部磁盘文件。仅针对确认路径的 AOITest 旧PID 9642 正常SIGTERM，Stars-X PID33471 未动。23:13重启 AOITest PID59529后自动刷新真实 Unity 程序集并执行强子回归；原始结果 Artifacts/EntityLifecycleRegression-20261221/LifecycleRegression.txt：Unity 2022.3.62f3c1 Metal，六算法均93/93，6/6 PASS，每算法6041死亡和6041重生、相同 digest 078DDF3F9941842D，覆盖候选ID、三态、活性、租约与实际 GameObject绑定（无GPU像素声明）。
23:14启动后实际 benchmark run 20261221T151438770Z 自行退出，保留35/36完成组、4221 CSV样本和25375事件。原始 partial 路径 Artifacts/LifecycleAoiBenchmark-20261221/Interrupted-20261221T151438770Z/，原RUNNING已失效，不能验收整轮。没有证明退出原因，只观察到进程消失、子服务 shutdown。23:16确认无 AOITest进程后由 LaunchServices 启动一次，独立 run 20261221T151708961Z；不覆盖前轮 partial。等待最终 PASS，不能提前报告完整结果。

## 实机性能结束（23:35）
完整独立 run 20261221T151708961Z，Status=PASS groups=36/36；4,320计量记录，25,375共同生命周期事件（含热身；死亡14,483、重生10,892），5,400次含热身oracle全部通过。GC线程计数校准 False，全部 NA；非渲染 Editor harness。核心结果表 Artifacts/LifecycleAoiBenchmark-20261221/LifecyclePerformanceReport.md；原始 Samples.csv、Events.csv、Summary.txt、Status.txt 同路径，旧 partial 单独归档。旺财已接收独立复算任务。已按新规范保留 AOITest Editor，未再次关闭或重启。
