# 摄像机 AOI 粗/精判定实机性能报告

狗子；2026-12-22 00:06 (UTC+8)。Run ID: 20261221T160606272Z。用户尚未验收。

## 结论

建议保留粗判定默认值。精确开关不改变 AOI 三态、预取、租约预算或回收路径，只收窄允许显示的实体集合。六组逐帧租约指纹及状态/事件指标一致；平均授权数从3998.28降至2296.04（-42.57%）。授权不是可见像素数，也不是GPU实际执行实例数。三种后端相同相机路径的三个采样点，18张真实离屏PNG按时间点六张字节完全相同。粗模式不调用精确平面测试，不代表Unity自身不做渲染剔除。

## 实测条件

Apple M1 Pro / Metal / Unity 2022.3.62f3c1 Built-in，真实 PlayMode、离屏 Camera.Render 640×360；200×200m，间隔1.5m，17,689静态逻辑实体，同相机轨迹。8/32m 双层网格，4096租约、每帧128创建、2s留存、预览2m、预取32、缓存256。每组20预热+120计时，六组720有效样本全部PASS，无跳过。预热不纳入性能CSV。

## 核心性能（毫秒）

| 后端 | 精确 | CPU均值 | P95 | P99 | 最低 | 最高 | Camera.Render墙钟均值 | 精确平面阶段均值 |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| GO | 0 | 6.799 | 8.436 | 9.132 | 5.583 | 9.397 | 1.273 | 0.000 |
| GO | 1 | 8.566 | 11.499 | 12.262 | 6.715 | 14.251 | 1.385 | 1.585 |
| GPU | 0 | 6.982 | 13.266 | 16.385 | 4.591 | 17.828 | 0.199 | 0.000 |
| GPU | 1 | 7.437 | 9.419 | 13.473 | 5.909 | 18.372 | 0.195 | 1.552 |
| Pooled | 0 | 6.861 | 11.848 | 15.014 | 5.040 | 17.162 | 0.229 | 0.000 |
| Pooled | 1 | 7.525 | 9.902 | 13.373 | 5.939 | 20.150 | 0.222 | 1.596 |

CPU阶段=相机姿态更新+粗桶查询/分区+租约+精确平面+授权+发布。独立真值、PNG/readback、GC校准不计入；Camera.Render 为CPU调用墙钟，非GPU耗时、非完整帧率。GC线程计数校准失败，全部NA，不等于0。

## 各阶段平均耗时（毫秒）

| 后端 | 精确 | Pose | Bucket | Lease | Planes | Authorize | Publish |
|---|---|---:|---:|---:|---:|---:|---:|
| GO | 0 | .007 | 5.414 | .531 | 0 | .031 | .816 |
| GO | 1 | .009 | 5.542 | .590 | 1.585 | .058 | .783 |
| GPU | 0 | .007 | 6.716 | .136 | 0 | .035 | .088 |
| GPU | 1 | .006 | 5.612 | .117 | 1.552 | .057 | .093 |
| Pooled | 0 | .007 | 6.580 | .146 | 0 | .040 | .088 |
| Pooled | 1 | .006 | 5.644 | .123 | 1.596 | .058 | .098 |

每项原始数值/最小最大/P50/P95/P99/最高最低5个含tick详见 [MetricSummary.csv](MetricSummary.csv)，统计采用 nearest rank。

## 实际授权与租约（全部三种后端相同）

| 指标 | 粗均值 | 精均值 |
|---|---:|---:|
| Inside | 9744.20 | 9744.20 |
| Preview | 232.46 | 232.46 |
| Desired | 4096 | 4096 |
| Leases | 4008.71 | 4008.71 |
| Authorized | 3998.28 | 2296.04 |
| Exact pass oracle | 2296.04 | 2296.04 |
| Plane tests | 0 | 9744.20 |
| Prefetched | 33.50 | 33.50 |
| Pending | 97.72 | 97.72 |
| Retained | 10.43 | 10.43 |
| Denied | 5648.20 | 5648.20 |
| Rents | 52.18 | 52.18 |
| Returns | 39.38 | 39.38 |

Inside平均9744.2远超4096租约上限。预算不足导致未租用实体，并非精确视锥错误；不能声称整个视锥全部实体皆绘制。

## 像素采样

各时间点全部六组PNG的SHA256相同；对应白色高亮像素：tick0=90051，59=101280，119=99319。仅证明离屏三个采样点的实际输出一致；不是逐帧像素、单实体可视性或最终游戏场景验证。

![GO粗 tick59](Renderer-0-Precise-0-Tick-59.png)

![GO精 tick59](Renderer-0-Precise-1-Tick-59.png)

## 回归及缺陷修复

专项真实Unity回归 [UnityCameraBucketRegression.txt](../CameraBucketRegression-20261222/UnityCameraBucketRegression.txt) PASS：40,082独立断言、1,006查询、2,828集成检查，三后端各24次精粗切换授权和租约检查；正交、透视、Boss、高Y、预算、留存和实际Demo入口。历史正交失败证据仍保留；原生角点函数结果与正交预期不一致，生产改用 ViewportToWorldPoint 八角点，强子独立解析oracle复验通过。调度识别显式失败行后自动退出 PlayMode；最终修复用同一现有 Editor 在EditMode native Refresh导入，通过新测试并恢复EditMode。

## 限制与建议

本轮为固定顺序单次测试，背景波动明显，GPU/Pooled 粗阶段bucket均值高于精模式；不可将两组差值全部归为精确算法开销。精确平面阶段直接实测约1.55–1.60ms。绝对CPU时序需重复交错顺序测量，Player/真机GPU计时与内存、GC、动态死亡重生并行、生产资源复杂度另测。不能用本报告与旧141组动态索引基准直接作差。

## 复现和证据

源码 Assets/AOITest/Core/AoiFrustumBenchmark.cs、Assets/Editor/AOITest/AoiFrustumBenchmarkEditor.cs。唯一已打开AOITest editor在EditMode时使用 AOITest 菜单专项入口或现有套件请求；完成自动恢复。原始 [Samples.csv](Samples.csv)、[Pixels.csv](Pixels.csv)、[Summary.txt](Summary.txt)、[Status.txt](Status.txt)、[SuiteStatus.txt](SuiteStatus.txt)、[RefreshStatus.txt](RefreshStatus.txt)、[Evidence-SHA256.txt](Evidence-SHA256.txt)。无需例行重启Editor。
