# 阿福｜AOI 粗格准入 + 可选真实视锥表现设计
日期：2026-12-21；设计稿，尚未实施或实际验收。新版预检 CURRENT 46b2cb8320e73cfd、exit0。当前7算法真实测试独立进行，本设计不改变现有 Assets、benchmark 与原三态真值。

## 1. 架构图
```mermaid
flowchart LR
  E["EntityCatalog<br/>真实 Bounds / slot + generation"] --> IDX["Incremental Loose Grid<br/>fine / coarse / Fat + Large"]
  C["Observer / Camera<br/>位置、投影、视图范围"] --> V["区域构造<br/>Inside / Preview 查询范围"]
  IDX --> B["QueryBucketMembers<br/>两层真实登记格 + Large虚拟格"]
  V --> B
  B --> Z["区域状态<br/>Inside优先、Preview、Outside"]
  Z --> R["资源/租约<br/>Inside允许实例化<br/>Preview限额预取<br/>Outside先隐藏/延时回收"]
  Z --> D["显示授权"]
  R --> D
  E --> F["可选 CameraPlanes<br/>真实 Bounds 相交"]
  C --> F
  F --> D
  D --> P["GO / GPU / Mesh 表现适配<br/>加载就绪且准入才显示"]
```

**核心约定**：同一套空间索引和格子三态，最后有两种显示模式。默认 Inspector 勾选项 UseFrustumVisibility=false；命中区域的登记实体就有资格加载和显示。勾选后，同样的加载资格，仅增加相机视锥判断。此开关不改变逻辑与FX生命周期、不直接改变索引、不改变预取策略。先限定新增第7种松散网格实时演示；原6种和7算法历史benchmark精确 Query 保持原定义。不假定 Linear/Octree 等也具有同样的格成员契约。

## 2. 类图与职责
```mermaid
classDiagram
  class IGridMembershipQuery {
    <<interface>>
    +QueryBucketMembers(region,results)
  }
  class IncrementalLooseGridCandidate {
    +Query(volume,results)
    +QueryBucketMembers(region,results)
    +FlushDirty()
    +MembershipRevision
  }
  class AoiRegionClassifier {
    +UpdateRegion(observer)
    +GetZone(slot) AoiZone
  }
  class ObserverRegion {
    +InsideEnvelope
    +PreviewEnvelope
    +CameraPlanes
    +CameraRevision
    +RegionRevision
  }
  class ViewVisibilityPolicy {
    +bool UseFrustumVisibility
    +CanShow(alive,zone,isLoaded,bounds,planes) bool
  }
  class ViewLeasePolicy {
    +ApplyZoneTransition(slot,generation,zone)
    +PrefetchWithinBudget()
    +ReleaseExpiredOutside()
  }
  class EntityCatalog {
    +GetActualBounds(slot)
    +GetGeneration(slot)
    +Revision
  }
  IncrementalLooseGridCandidate ..|> IGridMembershipQuery
  AoiRegionClassifier --> IGridMembershipQuery
  AoiRegionClassifier --> ObserverRegion
  ViewVisibilityPolicy --> ObserverRegion
  ViewVisibilityPolicy --> EntityCatalog
  ViewLeasePolicy --> AoiRegionClassifier
  ViewVisibilityPolicy --> ViewLeasePolicy
```
设计类名表示职责，不要求机械地创建六个新类型；现有 SelectedAoi/AoiDemo/CapsuleLeases 可复用。索引只返回空间候选，区域管理每个观察域的三态，资源策略管理加载/预取/回收，表现策略管理显隐。

## 3. 粗格候选 API：明确与精确查询分离
现有 IncrementalLooseGridCandidate.Query 最终 Body.Intersects 精筛，用于旧7算法 benchmark，**不能用它冒充粗模式**。
- 新增独立 QueryBucketMembers：把保守 XZ 查询范围量化成连续 fine（默认8m）和coarse（32m，即4倍）闭区间 cell range，读取实际登记成员，不以 ActualBounds.Intersects(region) 二次过滤。Fat覆盖邻格引入的保守假阳性是默认格准入模式允许的。
- 每个活slot只在一层登记，同层可跨多个桶。使用本次查询独立 stamp 去重；Inside与Preview两次查询各用新 stamp，状态合并 Inside 优先。不同observer的Zone不能混用。
- Large fallback 无真实普通桶，定义虚拟粗格：按 FatBounds 的XZ范围量化为粗格区间，与区域粗格区间相交才准入，禁止对每个observer无条件加入全部Large，也不以实际Body精筛区别对待。超 int 格量化使用安全 double 区间数学，不枚举天文数量的格。
- 大查询超过遍历预算时，可线性扫描活Entry，但仍按该Entry登记Fat的同层格范围相交判定，Large按虚拟粗格；不得退化为所有活体都显示，也不能退化成exact Query，否则语义在性能阈值处突变。
- 查询取已提交索引快照，跨多桶去重、死亡/旧代不可残留；新查询API保持旧 Query 语义不变。

## 4. 视角区域与防漏策略
1. 首版：真实渲染相机有限 near/far frustum 八角点的 XZ 包围盒作为 InsideEnvelope；以格成员映射为真正Inside区域。若配置玩家附近必须保留区域，则与该范围做并集；不使用玩家中心半径先剔除斜视相机远端。若限制AOI距离小于真实相机覆盖，必须明确为额外可见限制，不能承诺全视锥无漏。
2. PreviewEnvelope 为 InsideEnvelope 向XZ扩展缓冲宽度，可后续叠加相机移动方向预热预测；采用已确认原方案B，按预取并发/内存/时间预算获取资源，不创建实例。
3. 斜视角、高处、Boss大Bounds以及中心在外的实体必须候选保守覆盖。有限frustum八角AABB虽较宽但不会因只算 y=0 地面交点而漏高处对象；后续可证明地图/实体高度带安全后优化裁切，不能拿中心点替代 Bounds。Fat/格覆盖/大对象虚拟范围使实际Bounds与frustum相交者至少入Inside候选。
4. Camera位置、Yaw/Pitch、FOV、aspect、near/far、正交/透视切换均可能变化。相机拖动跟随实际观察者范围，主/预览observer未来独立保存三态；共享资源引用但关闭某observer不释放另一个的引用。本轮单observer演示不声称多相机接线完成。

## 5. 三态、资源与显示分离
| Zone | 加载/预取/回收（两模式一致） | 粗模式（默认false） | 精确模式（true） |
|---|---|---|---|
| Inside：任一Inside登记格命中 | 正常按预算加载/创建表现，逻辑不等加载 | 加载完成即可显示 | 加载完成且真实Bounds与相机视锥相交才显示 |
| Preview：不Inside但扩展区登记格命中 | 原B限额预取，不新造实例；既有实例隐藏保留 | 隐藏 | 隐藏 |
| Outside：两域均不命中 | 不新加载；先隐藏，外区超时/超预算后释放 | 隐藏 | 隐藏 |
| 死亡/真正注销 |取消未完成加载，按代际归还全部对应租约，不留幽灵ID | 隐藏/回收 | 隐藏/回收 |

可选精确开关仅影响最后显示逻辑；不会使Inside已加载物体因视锥外马上归还实例，切换开关不重新加载、不更改区域、预取、租约计数、逻辑状态。异步回调到达时要再确认slot+generation、当前区域和观察域，过期者归还资源。AOITest 无真实生产异步资源服务，若本轮仅做预取标记，则UI/报告明确“模拟预取”，不冒充真实资源加载。

精确判定采用 GeometryUtility.TestPlanesAABB(planes,currentActualBounds)：实际渲染相机六平面数组复用。相交为保守可见判定，包含部分露出；不表示整物体在屏、不表示像素可见、不判断遮挡、也不是遮挡剔除。模型动画产生的Bounds变化需被真实数据更新。默认false下不做这步额外检查。

**表现和容量约束**：现有 CapsuleLeases.MoveDynamic 按中心距取租约、固定圆形cap不适用于格准入。新增按去重Inside目标集的最小同步接口（保留已隐藏Outside的延时租约），容量上限/预算优先Inside，不能抛溢出异常或默默过滤大对象；超量明确等待加载数量/预算原因，不篡改AOI三态。Preview/Outside既有保留对象让位于当前Inside需求。三个后端共享以slot/identity为键的当前区域和显隐位；GPU/mesh 不得按世界坐标反查旧出生格纹理来确定不同实体颜色，实际租约与可见位独立，slot释放须清残留。老可视调试黑/Preview色可做独立Debug overlay，不能算正式准入显示；现有GO网格和GPU固定高度半径不支持任意实体独立尺寸时应补测试或标未实现，不宣称大Boss视觉已验。

## 6. 核心流程图
```mermaid
flowchart TD
  A["活体已注册"] --> B{"命中Inside格?"}
  B -->|否| C{"命中Preview格?"}
  C -->|是| D["限额预取<br/>禁止新实例<br/>已有隐藏"]
  C -->|否| E["外区隐藏<br/>超时/压力回收"]
  B -->|是| F["申请实例，异步完成验证代次"]
  F --> G{"已加载且仍Inside?"}
  G -->|否| H["等待或取消"]
  G -->|是| I{"启用精确视锥?"}
  I -->|否| J["允许显示"]
  I -->|是| K{"ActualBounds与Frustum相交?"}
  K -->|是| J
  K -->|否| L["仅隐藏，保留租约"]
```
死亡/注销是独立优先分支，不经过此图的资源延时保留。

## 7. Dirty分离与性能
- MembershipRevision：注册/注销/跨Fat重挂/换层/大对象虚拟格改变；observer查询格集或该revision改变才需要更新粗格区域。最小版全局revision触发，后续可用受影响dirtyCells优化。
- ActualBoundsRevision：格内运动不必重新登记，真实位置/尺寸变化须使严格模式重判相关Inside实体；粗模式准入不变。Generation守卫迟到更新。
- CameraRevision：范围格变化重查区域；相机矩阵改变但查询格集不变→严格模式只刷新视锥，粗模式不额外测试。切开关只需重新计算当前Inside显示位。可在单主线程 Update/LateUpdate 同步提交后，按同一版本发布表现；比帧内重复全量重建更稳定。
- 处理顺序：逻辑更新→索引Flush→区域查询/去重→三态差量→资源/租约策略→可选真实视锥→后端Publish。逻辑索引Fat阈值不作为显示滞回，观察者边界滞回另层。
- 指标拆分：双层/large粗查询、去重、区域分类、预取与实例等待/租约、精确平面测试数量及耗时、显示数量/提交耗时；不把旧exact Query毫秒与新粗查询不同输出语义混比。相机开关两模式相同格集合、实体输入、资源预算，通过独立实验比较。
- 现有七算法实验与原生命周期benchmark三态原封不动、新表现模式独立开关和实验目录，新方案不覆盖旧CSV。

## 8. 独立验收清单
| ID | 用例 | 独立预期 |
|---|---|---|
|P01|对象真实Body与region不相交，但Fat登记格命中Inside|BucketMembers返回，旧exact Query不返回；默认允许加载显示，证明未用精筛冒充粗查询|
|P02|同一对象跨多个fine或coarse格；Inside/Preview同时命中|候选和租约唯一，Inside优先；无重复发布|
|P03|Large中心远离observer但Bounds跨视锥；负坐标、极大查询、相切|虚拟格保守命中，无相交observer不准入，预算fallback与常规格语义一致|
|P04|完全视锥外、部分交叠、完全在内、被遮挡但相交的四只怪|False下InsideLoaded均允许显示；True仅完全在外关闭；遮挡仍不判断；加载/Zone不变|
|P05|俯视40度、摄像机远端、高/悬空Boss、中心外Bounds跨视锥|独立逐体Bounds平面oracle，受支持域视锥相交实体必有Inside粗候选；不以中心距离漏|
|P06|运行中勾选/取消精确，观察者不动|显示位实时更新；无新增加载/租还/索引成员变更|
|P07|真实Bounds在Fat内运动跨视锥|默认准入不变，严格显示及时变化，桶重挂=0|
|P08|摄像机旋转/投影变化但查询格集不变|粗模式不重复区域处理；严格模式重新判定显示|
|P09|Preview→Inside→Preview→Outside→Inside，边界来回|Preview预取不造实例，Inside申请，Outside先隐藏延时回收；已有租约复用|
|P10|异步加载中离开Inside、死亡新生和旧代回调|代际隔离、无幽灵实例或双释放；仅视锥外隐藏不释放|
|P11|切算法/三渲染后端、动态尺寸/跨出生格|逻辑身份不丢、显示位准确；无法实际正确画大对象时记录未通过/未支持，不能默许|
|P12|主观察域与预览observer并存/关闭|区域独立、共享资源仅引用，不释放另一个；单observer首版记录后续|
|P13|固定seed、0/10/100%移动、视角拖动、边界探针|同样的格集合/资源预算，分别测默认和精确；格候选数/实际显示数/平面测试开销分开|
|P14|大量粗格准入超过旧圆形容量|清晰可见安全预算/等待加载数，不异常、不静默裁剪状态或漏对象|
|P15|旧七算法运行与原exact Query/oracle比较|原输出契约、三态真值、历史CSV不受影响；新模式独立实验报告|

**当前未实施或验证**：三渲染后端真实画面、模拟预取之外的生产资源接线、同时多observer、遮挡、倾斜视锥运行正确性、性能结果。等待现有测试结束再串行合入和验收，不以此设计稿声称完成。
