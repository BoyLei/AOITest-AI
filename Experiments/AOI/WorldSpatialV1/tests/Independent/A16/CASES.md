# A16 独立验收：局部边界精判与复用（O03）

本套用例为 A16 非作者独测；产品仅以 `WorldSpatial.V1.Precision` 公开类型黑盒调用（真实 `LocalPrecisionEvaluator`、`BoxPrecisionView`、`PrecisionCoverage`、`OnDemandGeometry` 与 `StaticGeometry`），不修改产品源码，不调用产品自测或产品内部函数作真值。

## 独立真值与调用链

- 真值来源：设计 22/23（含 24 节）、C2 A16、test-design O03、A00 Contracts；`ReferenceOracle.cs` 只用闭区间外距、球体距离平方、轴对齐盒区间重叠及手算双矩形并集 L 形包含/分离公式，先算期望，再与产品结果比较，不复用产品 `ShapeGeometry`/`BoxPrecisionView` 的算法。
- 最短调用链：`LocalPrecisionEvaluator.EvaluateDynamic/EvaluateStatic(observer, entity, view, coverage, pose/shape or StaticGeometry)` → 校验/世代 → 缓存比对 → `ComputeProof`（完整覆盖格的 `ClassifyCell` 聚合）→ 快路或在证明不足时按需取得 B / 读取静态原形并调用 `IPrecisionView.Intersects`；产品返回值只与独立 Oracle 比较。
- 期望覆盖：完整覆盖且全内/全外才走证明快路；不完整、空、多格混合、未知谓词（含 (RegionCellRelation)99）、层不一致、贴边/非矩形/负格相切、Y 敏感、前缘入界、静态几何均按真实几何或保守回退核对。

## 正常臂与断言（Release）

命令：`dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A16/Independent.csproj -c Release`

断言组（合计 266 条，fault=none；详见 evidence/none.jsonl）：
- `o03.classify.*` / `o03.viewIntersects.*`：BoxPrecisionView 有限/无界格分类与球/盒/旋转局部中心精确相交对独立六面/球体公式核对。
- `o03.proof.inside.*` / `o03.proof.outside.*`：完整覆盖全内/全外快路，Inside/OutsideProof 计数与 BodyBuildCount=0，重复命中缓存不重建 B；快路无 Geometry B/标量调用。
- `o03.incomplete.*` / `o03.empty.*` / `o03.mixed.*` / `o03.unknown.*` / `o03.mixedLayer.*`：不完整/空/多格混合/一格内其余未知/未知谓词/层不一致均回退 ExactGeometry，真实 Intersects 调用计数可见。
- `o03.ySensitive.*` / `o03.negative.*` / `o03.negativeTangent.*`：Y 高/贴界敏感、负格完全内、负格相切（闭边界可见）、负格完全外证明；闭区间边界按球距离公式手算。
- `o03.nonRect.*`：L 形双矩形非矩形视域，完整内/孔洞格/贴边精确可见/混合格回退/远格全外证明；独立球体 vs 双矩形真值。
- `o03.frontEdge.*`：大体球中心在镜头外、前缘入界，格证明回退后精确可见。
- `o03.static.*`：静态盒三角网原形 ExactGeometry 可见/全外证明/Y 敏感、零动态 B、同实例缓存、新 StaticGeometry 实例使缓存失效。
- `o03.turn.*` / `o03.deform.*`：原地转镜 View.Version 变化（格关系不变）使旧证明/缓存失效并更新结果；同格变形（形状变化）及姿态版本变化使缓存失效并重建 B；不重复使用旧 B。
- `o03.coverage.*` / `o03.generation.*`：覆盖注册版本、格内容、观察者新世代、实体新世代分别使缓存失效；旧世代再次调用被拒绝；覆盖去重排序/构造复制。
- `o03.observers.*`：双观察者同实体不同视域结果隔离，各自抢占独立缓存；InvalidateObserver 只清指定观察者，另一观察者缓存仍命中；InvalidateEntity 清全部。
- `o03.coarse.*`：精判结果/评估器公开面不含粗区带 Zone，程序集不引用 Observer/Subscription 程序集，BodyDirtyWriteCount 恒 0。
- `o03.far.*` / `o03.local.*`：未进入局部候选的远怪不计数、不建 B、不增缓存；局部证明/精确结果复用与同修订 B 跨观察者共享调用计数佐证。
- `o03.validation.*`：非法 owner/格宽/层/负版本/视域边界/实体/观察者/位姿/形状/空视图拒绝且不污染计数或缓存。

## 可撤故障负控（测试侧包装器，不修改产品）

每种故障只在测试侧 `Subject` 包装器可撤注入，正常臂完全直通产品；故障臂必须 exit 3、指定红项断言存在且 ok=false、`negativeControl.<fault>.triggered=true`：

| 故障 | 测试侧注入 | 指定红项 |
| --- | --- | --- |
| height-ignore | 有限 BoxPrecisionView 改按 heightUnbounded=true 直通 | o03.ySensitive.outside |
| ignore-incomplete-coverage | 不完整 PrecisionCoverage 强制标为完整后再调产品 | o03.incomplete.decision |
| build-on-proof | 每次动态评估前先物化 BodyGeometry，模拟快路错误建 B | o03.proof.inside.noBodyBuild |
| stale-view-cache | 同一观察者/实体在视图版本变化后返回旧视图结果 | o03.turn.result |
| stale-static-cache | 新 StaticGeometry 实例时返回旧静态缓存结果 | o03.static.geometryInvalidates |

## 证据与哈希

`python3 run.py` 负责 Release 实跑正常臂与 5 个故障臂，写 `evidence/*.jsonl`、`stderr`、`run.log`、`source.sha256`、`receipt.json`，并复核退出码、断言一致性及负控命中；`receipt.json` 记录 productSha/suiteSha、各臂断言数与哈希。证据均已脱敏，不含个人绝对路径。

## 未验项

仅覆盖 A16 局部精判/证明/缓存/观察者隔离/静态与几何边界；不包含真实 Unity 资产、真实世界 A13/A14/A15/A23/A24 集成、A20 热路径 GC/性能、A22 云端性能或其他卡。
