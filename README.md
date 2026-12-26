# AOITest-AI

Unity 2022.3.62f3c1，独立 AOI 研究与可重复性能测试工程。打开 `Assets/Scenes/AOITest.unity` 进入 Play。WASD/方向键移动红色主节点；Q/E（Free Yaw）旋转相机；F 设置返回点、Home 返回。Inspector 可调距离、镜头、密度、UI 与随机移动；右上方 Adapter 选择六种空间算法，Vision 是另一个独立相机诊断开关。

## 当前验收与证据（2026-12-21）

- 六种空间算法：Linear、XZ fixed-grid、Mirror Grid2D、Horizon WorldGrid adapter、UnityOctree、NetOctree。
- 17,689 个逻辑实体（200×200 m、间距 1.5 m）；速度 0.25–1.1m/s，边界探针 273 个；三组移动比例 0/10/100%，30 组、5,400 个真实 Unity 测量帧。
- 同口径圆形 AOI（10m 内区、2m 缓冲、30m 创建半径）和 GameObject 运行方式；逐帧候选、租约和三态真值均通过。
- 结论：当前移动负载 Linear 最快；静态 XZ fixed-grid 最快。未证明移动端、IL2CPP 或 dirty-index 优化后的最终排名。
- [最终完整 HTML 报告（下载浏览）](Artifacts/MovingAoiBenchmark-20261221/PerformanceReport.html) · [Markdown](Artifacts/MovingAoiBenchmark-20261221/PerformanceReport.md) · [原始 CSV](Artifacts/MovingAoiBenchmark-20261221/CombinedSamples.csv) · [完整统计](Artifacts/MovingAoiBenchmark-20261221/MetricSummary.csv) · [完整证据 ZIP](Artifacts/MovingAoiBenchmark-20261221/AOITest-Performance-Evidence-20261221.zip)。
- [全部候选库分析与分级验证索引](Docs/LibraryResearch/README.md)。Vision 不属于候选查询索引；Roost 仅 API 静态核对，SpaceHash2 仅云端原生 .NET 验证，均无本次 Unity 帧数据。
- [23 项参数回归](Artifacts/ParameterAudit/UnityCameraAndParameterRegression.txt) · [测试说明](Artifacts/MovingAoiBenchmark-20261221/module-tests.md) · [独立复核](Artifacts/MovingAoiBenchmark-20261221/module-review.md)。
- 复算方法：在项目根执行 `python3 Artifacts/MovingAoiBenchmark-20261221/BuildPerformanceReport.py`，从三轮归档原始 CSV 和 PASS 回执生成四份报告。上传前在独立目录重新生成，四个文件逐字节一致。
- UI Scale 2.5、Minimap 450 已实机设置；当前场景保存值仍是 2、232，Play 内设置不自动持久化。新增脚本字段初始化值为 2.5/450，Inspector 可修改。历史文档参数以各次实验为准。

## 历史记录（以下保留各阶段原样，不代表当前默认值）

# AOITest 3D (standalone)
Unity 2022.3.62f3c1. Open `Assets/Scenes/AOITest.unity`, enter Play. The red Main Node is followed by the perspective Camera, fixed at a 40° depression angle. **WASD / arrows** move the node, **F** memorizes its position, **Home** returns. The height slider changes the actual camera from 8 to 65 metres without changing pitch or leaving the node; optional Q/E changes yaw. Click/drag the lower-right overview to move the target. The left-top dropdown selects one of six query adapters.

- The 200×200 m ground is real 3D geometry with 1 m lines and 10 m guides. 40,000 deterministic capsule descriptors remain in the data; only centers at most 50 m from the node enter render batches. Capsule total height is 1.20 m, with spherical end caps and 16 radius tiers from 0.20 to 0.50 m. No GameObject per capsule, no target prefab load. The red main node is its own GameObject.
- **White** = inner. **Dark red** = buffer. **Black** = beyond inner/buffer, still within the 50 m activation circle. Turn off **Show black outside AOI** to omit black instances from rendering; counts stay unchanged. Beyond 50 m has no capsule presentation. The actual Camera frustum controls which submitted objects can be seen; its visible estimate is separate from AOI classification.
- The green/amber outlines are the tested classification boundaries, not illustrations. Linear/NetOctree/UnityOctree use round 15 m inner and 23 m buffer thresholds. FixedGrid/Mirror/Horizon use actual **3×3 and 5×5** cell policies centered on the node's **current cell** (10 m cells, not the original adapter index cell sizes); the outlines step as the node crosses cells. Blue is the independent 50 m activation boundary. At a cell corner the square is deliberately not a 15 m radius.
- Exactly two built-in baselines (linear and XZ fixed grid) and four original-source-based adapters (Mirror Grid2D, Horizon WorldGrid subset, NetOctree, UnityOctree). These libraries supply candidates; the sample's policy owns the final color. Vision is an optional camera diagnostic, not a seventh spatial adapter. The 18 investigated libraries are in their own report categories inside `Reference` and `Assets/AOITest/Test*`; diagnostics/native evidence does not imply a real Unity adapter.
- HUD separates candidate lookup, classification, build and retained mesh refresh. They aren't GPU or production benchmark results.

## Verification
Prior six-backend screenshots, the original 3D run and the old renderer source snapshot remain separately in `Artifacts`. For the current renderer, use the guarded verification below, not an unattended manual Play session. Automated tests drive positions and selectors, not physical keyboard/mouse. No Project3D changes.

## Smooth static renderer
A 10 m rendering tile owns immutable capsule geometry. Its mesh is written once at startup, then Unity's camera culls tiles and the vertex shader reads the selected AOI backend's authoritative per-capsule state. Each state is a byte in a point-sampled 200×200 R8 texture; only changed slots are written to the CPU mask, and the GPU upload is 40,000 bytes only when any slot changes. Translation still makes the selected backend query the new candidates. A camera-only rotation or height change does not requery the static spatial index. The main world shader state and outlines are published in the same Unity frame as classification, with no 100 ms timer. Only the minimap texture has a separate 200 ms refresh limit. The demo does not set a target framerate or change vSync; the Unity project/editor and display retain their normal settings.

Optional black remains a shader toggle; outside 50 m is always clipped, and far tile renderers are inactive. The original full per-frame instancing renderer was not restored. Safety test: `/usr/bin/python3 Tools/guarded_unity.py` only when this project is closed and a bounded retest is approved; the tool auto-exits with its original lifetime-footprint cap and hard timeout. New motion metrics and the tiny RGB world-pixel assertion are available in that test. Earlier guarded-run metrics and screenshots are historical. Performance of this stage requires current Unity evidence.

## 当前版：四个独立模块和三种渲染器

打开 Assets/Scenes/AOITest.unity → Play。「Adapter」六种算法；底部「GameObject」（默认）、「GPU indirect」、「Pooled Mesh」分开切换，真正改变任一选择都会清掉旧呈现和 50m 旧租约，再按当前位置重建；同项/不支持不会清租，普通移动仍仅更新边缘差分。GameObject 使用共享模型材质和惰性槽位，GPU indirect 使用独立持久相机命令，Pooled Mesh 是持久合并网格，不复用原先引发内存异常的每帧绘制方式。没有强设帧率；相机与场景颜色同帧，200ms 只用于小地图。新测试结论与代码入口见 [四模块改造](Artifacts/FourModuleAoi/module-plan.md) 和 [测试](Artifacts/FourModuleAoi/module-tests.md)。发布时真实 Unity 编译及 Metal 三档验收尚未完成，仅 C# 离线编译和实际租约逻辑的逐格验证已通过。不声称打包 Player（Shader.Find 可能剥离）。

### EntityData 逻辑层
`Assets/AOITest/Core/EntityData.cs` 独立持有 40,000 条固定格逻辑实体（稳定 ID 1–40,000、地面位置和半径）；这些数据不由 AOI 或胶囊视图创建和销毁。索引/相机包围盒及三种视图的坐标由逻辑数据派生，切换只重建当前 50m 视图和租约。主角色同样先更新逻辑位置，ID 固定为 -1，再驱动 AOI/相机。固定格胶囊不支持写入位置：若改为可移动实体，需要另做位置变更同步、索引与 50m 租约更新。未改 Project3D。

### 当前参数（取代以前的 50m / 15m / 23m 实验）
默认 GameObject，只为 30m 圆内中心点持有胶囊；正离开的槽优先被当帧进入者复用，没复用的 GameObject 立即隐藏、帧末销毁。未进圈保留 EntityData，没绑定视图。HUD 分开显示逻辑实体、30m 租约、当下分配/绑定 GO 数与物理容量 3072。Inside 白、Preview 暗红、Outside 黑（只对 30m 内诊断；可关），没有额外 AOI 状态或动态迟滞。圆算法内半径 10m、外半径 12m；网格 3×3 内框边长 20m，单格 20/3m，四侧各扩 2m 后外框边长 24m；边界线与判区相同。正中心圆区理论/逻辑实测租约 2828，白316、暗红132、黑2380；向右平移1m：退60、借60、保留2768。历史实机图/日志仍是历史版本，不作本次实机依据。

## 2026-12-20：实时参数与界面
场景 `Assets/Scenes/AOITest.unity`，Hierarchy 选择 **AOI Demo - press Play**。Inspector 的 World and capsule data / AOI distances / Camera and input / UI 分组可在 Play 中修改。停止 Play 后 Unity 按常规恢复场景保存值；想持久化参数请在非 Play 状态修改并保存场景。
- 怪物间距默认 1.5m；200m 地图 133×133 = 17,689 个逻辑实体，默认 30m 创建半径在中心租用 1,254 个表现槽。仍只增减进入/退出的胶囊。
- 相机高度默认 20m（旧 25m），俯角 40°、FOV 60°；相机、移动速度和 yaw 可实时调节。
- 世界大小、间距、胶囊高/半径范围、AOI 内区/缓冲/创建距离可修改；结构参数变化才重建数据索引及表现槽，移动仍增量更新。为防止测试工程内存暴涨，最多 400×400 逻辑格，创建半径限制为 30 个间距；请求值保留在 Inspector，不由运行时回写。创建半径优先扩展以覆盖圆形及九宫格的最远角落；达到内存上限才缩减实际 AOI 半径与缓冲距离。Inspector 下方提示实际生效数值与限制原因。
- 小地图左上，操作面板右上默认 2 倍，窗口不足时自动缩小。渲染模式和算法亦可在 Inspector 选择。
- 测试报告：`Artifacts/FourModuleAoi/live-config-probe-20261220.txt`。真实 Unity C# 引用离线编译通过，五组配置的数学/租约独立验证通过；当前 Unity 进程仍未重新导入，屏幕捕获失败，GPU/实际 UI 和帧时间未做运行验收。不要将此前旧版画面报告当成这版证据。
