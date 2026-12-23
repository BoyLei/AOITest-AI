# A05 独立测试｜实际几何按需构建（F02 + O03）

依据 `Docs/WorldSpatialV1/design/05.md`、`Docs/WorldSpatialV1/plan/C2.md`（A05）、`Docs/WorldSpatialV1/plan/test-design.md`（F02/O03）、`Experiments/AOI/WorldSpatialV1/Contracts/CONTRACT.md` 与产品公开源码独立设计；未复用作者自测 `Geometry/SelfTest/Program.cs`。所有期望值来自测试内独立真值 `Oracle.cs`（Rodrigues 叉积旋转、15 轴 SAT、线段到闭盒凸距离三分搜索、L 形两矩形/两长方体解析分解、独立三角面投影与手算钉死值），不调用任何产品几何函数求期望。

## 最短调用链与职责

- 普通登记：`OnDemandGeometry.ComputeRegistrationExtent(RealPose, ShapeConfig, margin)` → 校验 → `ShapeGeometry.ComputeBounds` → 可选 `WorldBounds.Expand(margin)` → `RegistrationExtent(version, bounds)`，`RegistrationScalarCount++`；不构造/不缓存 `BodyGeometry`，`BodyBuildCount` 不变。
- 精判按需：`OnDemandGeometry.GetBody` → 以 `(Owner, PoseVersion, ShapeVersion)` 为键查缓存 → 同键且 `Matches(pose, shape)` 时复用同一只读实例并计 `BodyReuseCount`；否则 `new BodyGeometry(...)`（含 `WorldCenter`、三轴、紧致 AABB）、淘汰旧缓存计 `BodyInvalidationCount`、`BodyBuildCount++`；`Invalidate(entity)` 显式淘汰。
- 静态原形：`StaticGeometry` 冻结包提供的真实占格与世界空间三角网，自动识别共面平面或封闭实体；`Occupies` 二分查真实占格，`ContainsPoint`/`IntersectsBounds` 按原形精确判定，绝不按外接盒填补凹洞。

## 独立真值与用例

|编号|覆盖与手算真值|负控|
|---|---|---|
|G01|q=qY(30°)·qX(60°)=(0.482963,0.224144,−0.129410,0.836516)，手算轴 (√3/2,0,−1/2)\|(√3/4,1/2,3/4)\|(1/4,−√3/2,1/4)，外接半长 (4.78814,0.58660,3.29330)；仅 worldY×axisX 交叉轴分离：AABB 中心 (−0.5,0,−2.5) 假（间隙 0.81603）、(0,0,−1.5) 真；位于 OBB AABB 内的中心 (−3,0,3.75) 假（间隙 0.14856）、(−3,0,3.5) 真；25 格独立 SAT 对照|粗筛 AABB 命中但真实形状分离的旋转盒|
|G02|球 r=2 在 x=2 相切真、x=2.01 假；盒半长 2 面/角相切真、+0.001 假；胶囊 r=1 H=6 侧面 x=1 相切真、1.001 假；旋转盒沿 AxisX 恰 5 m 面接触真、外移 0.5 m 假|边界闭区间与严格分离探针|
|G03|契约旋转偏心例 origin (10,0,0)、LocalCenter (1,0,0)、+90° 绕 Y → 世界中心 (10,0,−1)、包围 [9,11]×[−1,1]×[−2,0]、轴 (0,0,−1)\|(0,1,0)\|(1,0,0)；一般倾斜偏心与 9 点独立网格|忽略中心偏移或绕世界原点旋转 AABB 会红|
|G04|胶囊 r=1 H=6、旋转偏心；轴/端点/边界由独立解析真值比对，49 格独立凸距离对照；H=2r 退化包围 ±1.5|把胶囊当外接盒或错误半段长会红|
|G05|平面 L 与实体 L（5 格 {(0,0),(1,0),(2,0),(0,1),(0,2)}，空洞 (1,1)）：36 平面点+36 平面盒、144 实体点+36 实体盒全量解析对照；空洞格内闭盒 [10,14]×[1,3]×[10,14] 假、凹角相切真、严格入洞假；无网格解析球静态对照；构造后改动输入数组不影响冻结对象|外接矩形填满凹洞会红|
|G06|60 帧普通移动仅标量：scalar=60、bodyBuild=0、cached=0；两观察者共享同版 `BodyGeometry`（引用相同，build=1、reuse=1）；姿态版本/形状版本/同版本形状内容变化分别失效重建；`Invalidate` 与过期 `Invalidate`；非法余量/位姿/形状/四元数抛 `ArgumentOutOfRangeException` 且计数不变|按需精判被误计入普通帧或旧版本复用会红|
|G07|静态实体 200 帧重复真实占格/原形点盒查询，结果与解析真值一致，原形与占格无重构|—|

## 证据与边界

- 脱敏证据：`evidence/receipt.json`、`evidence/trace.jsonl`、`evidence/run.log`；仅含相对路径、产品与套件 SHA-256、断言计数。
- 实跑：`dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A05/Independent.csproj -c Release`，退出码 0，**52 断言通过、0 失败、首个错误 none**。
- 未验证：Unity 运行时、完整 AOI 世界集成与 A22 云端性能不在 A05 单卡范围；本测试证明该几何模块的按需构建与静态原形真值，不声称全局帧耗时收益。
