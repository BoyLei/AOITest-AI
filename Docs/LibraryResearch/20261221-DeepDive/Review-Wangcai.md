# 旺财｜第三方 AOI 库初稿独立复核
2026-12-21 22:15 SGT｜基线 AOITest 879f3fd。只审其他作者 12 份，不审自己的 4 份。下面是源码逐项核对、历史数据复核和 Mermaid 结构检查，未重新运行 Unity、原生测试或 Mermaid 渲染。不把静态范围的通过当作生产运行验收。

| 报告 | 独立核查证据 / 重点 | 结果 |
|---|---|---|
| NetOctree（强子） | 两份 PointOctree/Node，NetOctreeCandidate.cs 63–190，移动逐项 Remove/Add、快照 Array.Copy，球膨胀系数及 AABB 二次精筛。历史 52 断言、动态报告三表均核对；100% core 17.166 / P95 19.287 / P99 23.342 ms。三图架构、类、流程明确适配器与上游边界。 | 静态通过 |
| UnityOctree（强子） | Vendor/PointOctree、PointOctreeNode，UnityOctreeCandidate.cs 63–179；同样的保守球/真实 AABB、Center 更新 Remove/Add，非 BoundsOctree；100% core 15.270 / P95 17.265 / P99 22.115 ms 原表一致；52 历史断言；三图覆盖。 | 静态通过 |
| NativeTrees（强子） | NativeOctree.cs.txt L14–108（支持范围/无 Remove Update/未来 frustum、两个 native maps）、L116–242 插入、分裂与临时对象数组、L436–447 Dispose；包 manifest 2021.3、Burst 1.6.6/Collections 1.4.0，版本组合未验证，并非证明编译失败。三图覆盖已知插入，不虚构未取得 range partial。 | 静态通过；保留范围查询证据缺口，无运行结论 |
| OrthoTree（强子） | GitHub 固定文件 blob f47846e90d22f82326e7191a121231de2bd5abe4；L8362–8434、9903、13622–13694、13785–13789：Update/RangeSearch 转发、数据与树失败恢复边界；compare.cpp.txt 的严格球判定、103点×150帧×2观察者×3 检查+150=92,850；130→2 翻转是夹具滞回。三图覆盖。 | 静态通过；非动态/Unity证据 |
| Nanoflann（强子） | GitHub 固定头 blob 8a94aa1d7d1005eeada12efee8e45e2d3234b766；2918静态 adaptor、3183 radiusSearch、3563动态 adaptor、3671/3728 add/remove，及原始 fixture 的平方距离、严格边界、计数92,850；数据点未动，报告没有把其他 adaptor 当实测。三图覆盖。 | 静态通过 |
| Horizon（阿福） | 核原 solver StreamSetSolver.cs L8–58：三集合重建，Load/Unload 圆、critical、速度>1的预测路径、providers、pinned、keep.UnionWith(desired)。AOITest HorizonGridCandidate 独立实现 8m网格、多格对象、候选stamp、精判；历史21断言与统一 benchmark 数值，不能把二者性能混同。四图覆盖。 | 静态通过 |
| Vision（阿福） | AoiDemo.UI.cs L127–152 visionSpheres仅首次构造；AoiDemo.cs L292–299 rebuild重置；全 Assets .cs 检索 UpdateSubjects 只见定义，即静态证据支持动态位置更新未接通。Previous-Mac-Metal-Results.txt 历史测试，CullingGroup 是诊断不在六算法排名。四图覆盖且问题标为非运行确认。 | 静态通过；建议动态视锥测试作为下一步 |
| GodotRust（阿福） | GitHub 固定 broadcast.rs blob 20414ed93ad66aaba5a32ba523f273ec9ab8c279。L288–335 floor/hash buckets单格及候选Vec按总量预留，L551–567 进/出滞回 inclusive，L575–660 已认证peer/shared grid每tick、baseline pending跳过、self补查；网络层与客户端显影分离。四图覆盖；无原生/Unity复跑。 | 静态通过 |
| FishNet（狗子） | DistanceCondition 源码：半径平方、历史观众放宽、inclusive、任一 owned 对象满足即 true、notProcessed=false；Timed与 Setter。历史 FishNet/Mirage 共14/14原始日志核对，未误成完整网络运行。三图覆盖。 | 静态通过 |
| Mirage（狗子） | NetworkProximityChecker.cs 源：严格小于、ForceHidden早退、玩家认证检查、无滞回；同样14/14共同原始日志。报告样本的“六次采样进入后发生五次切换”可改为“七次采样共五次切换（最后一次无变化）”，避免把样本总次数与首六次混淆。三图覆盖。 | 静态通过；建议文字澄清 |
| UnityNetcodeEntities（狗子） | 固定 UpdateConnectionPositionSystem.cs.txt L9–73：Require/ServerSimulation、匹配 NetworkId 无位置、开关切换 singleton与自动添加分区、添加位置/未删已有位置、销毁恢复。7.2包内部未知与旧1.0文档分界清楚；manifest 6000.7.0b10/Entities6.7/Netcode7.2 未运行。三图覆盖。 | 静态通过 |
| CloudwuAoi（狗子） | Fixed aoi.c blob eea7bb095027705357bfbbd742a6b48a4b2d30cf L437–454。**初稿确定性错误**：函数读取局部快照 int mode=obj->mode；两个分支均判断局部 mode，清 obj->mode 不影响第二分支，移动双角色正确同时进入两 move 组。原报告声称 marker 落入静态组并推断漏报风险，应删除；历史13断言未覆盖双角色可保留。其余阈值、hot pairs、无 Leave、历史fixture边界核对。已通知作者更正，等待修版后二次验收。三图覆盖。 | 退回修订该错误 |

所有 12 份各含至少三段 Mermaid，按人工阅读核实结构内容与所述类型/流程；未做渲染语法验收。所有源库历史运行记录只作为引用，不冒充本轮重跑。静态通过不代表可商用/可直接集成，测试边界以各报告为准。

## 修订稿回读与冻结

22:17：CloudwuAoi 已修正双角色 mode 快照、5/10/20 为世界单位；Mirage 已修正七次采样共五次切换。复读源码与修订描述相符，取消退回阻断，12 份均为各自证据范围内静态通过。以下为本次复核冻结 SHA-256：

| 文件 | SHA-256 | 结论 |
|---|---|---|
| NetOctree.md | `2feaed8fcfb35d6093f128a4025bf85dc08e736db2b26a1264d8406289ade2f7` | 静态通过 |
| UnityOctree.md | `68915997c46c54013e5665e6c6b8a780c0f48c32af58b184de695dfec816b5ad` | 静态通过 |
| NativeTrees.md | `ddf079d6387d479322d89c9916c7c232f445dfbf89b430eb80228b760015ecb4` | 静态通过 |
| OrthoTree.md | `bf0de29ed69197fd8cffc5a9357a299fd00bcc1ba592e6386e94aa8b4209c33a` | 静态通过 |
| Nanoflann.md | `78c0271039ea60465cb0d484ac9efdb60761b433107bb9e0687b6a0796506b6d` | 静态通过 |
| Horizon.md | `1d3a5070d649b28e33ca273f65cf4ccc9830aef1ddb5a2d75908bc9acc917d69` | 静态通过 |
| Vision.md | `6758b97eea834287d18a2aec22f2334db7b2ccd2407c96705f7f738a0ab16614` | 静态通过 |
| GodotRust.md | `63d9a9e4cb23068fcbdb958621d4c2e6a94a23c1c37e9c5f4222322a7ccdb5a9` | 静态通过 |
| FishNet.md | `c4b5312fed85a1feb91fd32a214c1f5e64e0d618febec0d10475590597a5f65e` | 静态通过 |
| Mirage.md | `4d73e76d4072a5113ae3f506b075b0fed18a71157e6426a7ad084e28c1e7aa56` | 静态通过 |
| UnityNetcodeEntities.md | `a71e60d5517318f7a3a0847f41fcff1905c35fa3cfd7283287f69011afe5f002` | 静态通过 |
| CloudwuAoi.md | `502f03a9b50dcf1f5c55803324d3179213c9428fde5de6dfd0cbd4f3f4ad938c` | 静态通过 |
