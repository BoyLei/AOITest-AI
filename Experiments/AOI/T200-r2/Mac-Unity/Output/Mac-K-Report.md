# 固定200ms客户端承诺计划：T200 r2 本机独立复测

2026-12-22；Apple M1 Pro（8核）、16GB，macOS 27.2.1，Unity 2022.3.62f3c1 ARM64 原生 Editor、Mono、batchmode/nographics。只测K，不跑50ms性能。

## 测量口径

同一程序集与同一200ms归属控制器、同一17,689满移公开轨迹、同一每帧真实B/双观察者：O=v3.2 DirectionalDualBoundsGrowInPlace；N=DirectionalDualBoundsCommittedTime200。单位为 AOI 路径每帧 CPU 墙时（含本帧样本入队、Flush、提交新控制计划、两观察者等操作；不含场景渲染、编辑器开销/工程导入、计数读回和全量真值扫描），不是整款游戏帧率。计划输入传递和发布计时，不读取未来轨迹。生产控制器未接入，不能推出线上混合实体总体提升。

项目正式路径/默认策略未动。独立项目只用接口声明，不引入几何替身：Bounds、Vector3来自UnityEngine.CoreModule；十源清单SHA 7e3740d2e56877cfc5decddf0a4448e91de1dbe228f8d1a5b823c28765adf1fc，10/10内容验证。

## 结果

每个种子两组镜像（0 ONNO、1 NOON），8次独立 Editor 进程：每次60帧预热＋240帧测量；每臂960帧。500实体的两个小规模冒烟（含56组5,256项断言）另存，不混入。

- all: 平均 17.6827→7.3319ms（-58.54%）；P95 37.9615→30.1000ms（-20.71%）。

- commit: 平均 38.9933→30.3053ms（-22.28%）；P95 42.7288→31.5561ms（-26.15%）。

- ordinary: 平均 15.7453→5.2434ms（-66.70%）；P95 17.8211→6.1053ms（-65.74%）。

- 种子0镜像0 均值 18.0840→7.5344ms（-58.34%），P95 39.1645→30.1129ms。

- 种子0镜像1 均值 17.5767→7.0042ms（-60.15%），P95 37.8002→29.6843ms。

- 种子1镜像0 均值 17.3429→7.4013ms（-57.32%），P95 37.3636→30.0946ms。

- 种子1镜像1 均值 17.7271→7.3878ms（-58.32%），P95 38.0906→30.4246ms。

## 收益与代价

- samples_ms 平均 8.7771→2.3242，P95 9.4530→2.8477。

- flush_ms 平均 7.8712→2.5944，P95 21.4817→3.4506。

- command_ms 平均 0.6122→1.9815，P95 7.1778→23.6553。

- seal_ms 平均 0.0006→0.0004，P95 0.0028→0.0008。

- query_ms 平均 0.3736→0.3779，P95 0.4407→0.4750。

- bytes 平均 0.0000→0.0000，P95 0.0000→0.0000。

- TotalT200PlanBuilds: 0→1,415,120。

- TotalT200InA: 0→445,652。

- TotalT200GrowFull: 0→897,600。

- TotalT200Prefix: 0→66,288。

- TotalT200Fallbacks: 0→5,580。

- TotalT200Skips: 0→15,181,846。

- TotalT200ActualChecks: 0→1,407,870。

- TotalT200IssueContains: 0→4,067,718。

- TotalT200IssueRange: 0→2,719,158。

- TotalT200MemberChecks: 0→3,521,060。

- TotalT200MetaGrowth: 0→962,526。

- TotalT200DueActualMetaGrowth: 0→34。

- TotalT200BodyQueues: 0→16,589,716。

- TotalSpatialEnqueues: 16,981,440→391,724。

- TotalSpatialReindexes: 93,752→72,144。

- TotalDualActualFormalChecks: 1,691,786→71,104。

- TotalDualAreaChecks: 15,588,222→320,620。

- TotalActualBodyWrites: 16,981,440→16,981,440。

- adds: 102,004→97,534。

- removes: 62,822→50,788。

- main_extra: 304,320→307,228。

- remote_extra: 391,560→395,718。

- main_truth: 259,382→259,382。

- remote_truth: 177,222→177,222。

实际发布免几何占比 89.40%。两物理队列合计：16,981,440→16,981,440。

本机两臂逐帧核验：输入、公开实际B及全扫描精确可见结果均无差。跨平台严格校验曾失败，初次脚本保留：正式1,920帧的坐标位哈希均不同。本机两臂坐标哈希逐帧相同。Mac与Linux所有1,920帧的公开样本/指令数量、两位观察者精确可见集合哈希均相同；真实重登记个别帧计数差最多3，并非跨平台逐位完全同轨。未定位具体不同的实体或浮点指令，不据此归因；不混算云与本机耗时。

## 证据与复跑

Output/*.csv 为本机原始帧、配对、聚合表；*.info、*.ok、运行顺序以及*.evidence.log是Unity实机运行凭证。原编辑器日志内有机器标识和许可证连接详情，出包仅保留与运行版本、架构和通过状态有关的摘录。UnityProbe内不含Library/缓存或原项目源码，仅本次10个冻结产品源、可执行测试与接口声明。可按run_unity.py运行本地已安装Unity；运行前复制成新目录并清空所复制的Output，避免覆盖正式记录。复算直接使用analyze_mac.py，若需要跨平台真值复核，需将云端独测包中performance/raw/*.csv 放到Source/performance/raw。
