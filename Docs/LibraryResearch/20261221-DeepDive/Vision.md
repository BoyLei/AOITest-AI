# 阿福｜MackySoft Vision 1.2.1：每相机可见性诊断，而不是 AOI 空间索引

2026-12-21 · 作者稿（最终验收状态见 FinalReview-Afei.md）  
AOITest 基线 `879f3fd12bb7c7b9074576b77b3afa54bb4316eb`，上游 [a4432d41e3582a039cfb2e66070531a2a014120f](https://github.com/mackysoft/Vision/tree/a4432d41e3582a039cfb2e66070531a2a014120f)，MIT。冻结完整原仓档案在 Reference/TestVision，其 Runtime 原样导入；仅原上游 NUnit 测试未导入。本文静态读源码和历史实际相机证据，不重复开启 Unity。

## 1. 架构图：观察相机已经完成的裁剪

```mermaid
flowchart LR
  D["逻辑位置/保守球"] --> T["ICullingTarget"]
  T --> P["CullingGroupProxy<br/>注册、队列、球形数组"]
  P --> CG["Unity CullingGroup<br/>targetCamera + distance reference"]
  C["实际可渲染 Camera"] --> CG
  CG --> E["CullingGroupEvent<br/>index、visible、distance band"]
  E --> P
  P --> T
  T --> U["可选 Renderer/Behaviour/GameObject utility"]
  T --> A["AOITest 可见计数诊断<br/>不控制实体租约"]
```

Vision 的核心不是哈希格、八叉树、视锥几何算法，而是 Unity Native CullingGroup 的 C# 包装。Unity 负责基于指定 Camera 剔除、距离分带并在渲染相关阶段更新状态。Vision 自己持有目标和包围球，对变化事件转发到目标。没有可直接用于“尚未申请资源”的同步空间索引输出。可用逻辑位置构造球且不创建实体 View，但首个回调仍受相机实际剔除时序约束。参见 [Unity 2022.3 CullingGroup API](https://docs.unity3d.com/2022.3/Documentation/Manual/CullingGroupAPI.html)。

## 2. 类图：真实类型与诊断外层

```mermaid
classDiagram
  class CullingGroupProxy {
    -CullingGroup m_CullingGroup
    -BoundingSphere[] m_BoundingSpheres
    -List m_Targets
    -HashSet m_TargetsToAdd
    -HashSet m_TargetsToRemove
    -TemporaryArray m_DynamicTargetIndices
    -CullingGroupProxy[] m_Groups$
    +TargetCamera
    +DistanceReferencePoint
    +BoundingDistances
    +TargetsUpdateMode
    +Add(ICullingTarget)
    +Remove(ICullingTarget)
    +UpdateTargets()
    +UpdateDynamicTargets()
    +UpdateAllBoundingSphereTransforms()
    +UpdateDynamicBoundingSphereTransforms()
    +IsVisible(ICullingTarget)
    +GetDistance(ICullingTarget)
  }
  class ICullingTarget {
    <<interface>>
    +BoundingSphereUpdateMode
    +BoundingSphere
    +OnStateChanged
    +UpdateAndGetBoundingSphere()
    +IsVisible()
    +GetDistance()
  }
  class CullingTargetBehaviour {
    -Transform m_Transform
    -CullingGroupProxy m_Group
    -BoundingSphere m_BoundingSphere
    -float m_Radius
    -CullingGroupKey m_GroupKey
    +UpdateAndGetBoundingSphere()
    +IsVisible()
    +GetDistance()
  }
  class CullingGroupKey {
    -int m_Index
    +None
  }
  class VisionSettings {
    -List m_GroupKeyDefinitions
    +Instance$
  }
  class CullingGroup {
    +targetCamera
    +onStateChanged
    +SetBoundingSpheres()
    +SetBoundingSphereCount()
    +SetBoundingDistances()
    +IsVisible()
    +GetDistance()
  }
  class VisionCullingDiagnostic {
    -Observer primary
    -Observer preview
    +Configure()
    +UpdateSubjects()
    +Clear()
    +Summary
  }
  class Observer {
    +Camera Camera
    +GameObject Object
    +CullingGroupProxy Group
    +Sphere[] Spheres
    +int Visible
    +int Transitions
  }
  class Sphere {
    -CullingGroupProxy group
    -bool reportedVisible
    +Set(BoundingSphere)
    +UpdateAndGetBoundingSphere()
  }
  CullingGroupProxy *-- CullingGroup
  CullingGroupProxy o-- ICullingTarget
  CullingGroupProxy --> CullingGroupKey
  VisionSettings --> CullingGroupKey
  CullingTargetBehaviour ..|> ICullingTarget
  CullingTargetBehaviour --> CullingGroupProxy
  VisionCullingDiagnostic *-- Observer
  Observer *-- Sphere
  Observer --> CullingGroupProxy
  Sphere ..|> ICullingTarget
```

`CullingGroupProxy`、`CullingTargetBehaviour`、`CullingGroupKey`、`VisionSettings` 来自原库；`CullingGroup` 是 Unity API；后三个诊断类型在 `Assets/AOITest/TestVision/VisionCullingDiagnostic.cs`。类图并非假定的 AOI 生产架构。

## 3. 原库的数据和运行过程

### 3.1 登记与实体索引更新

- Awake 新建 CullingGroup，赋 TargetCamera、距离 reference、距离数组（未提供使用 `{0,+∞}`）；通过事件的 index 去 `m_Targets[index]` 并调用目标回调（CullingGroupProxy.cs:146–153）。
- Add/Remove 是待处理 HashSet，互相抵消待处理相反操作；**不是立即修改引擎目标**（:211–224）。UpdateTargets 先删再加 List；只要有登记变化，就按 NextPowerOfTwo 且最小16 的容量重建球数组（仅容量不等才新分配），重新计算全部球和动态 id；SetBoundingSphereCount(0) 后设置数组/新计数，清旧状态防止错误漏事件（:251–300）。
- 每个目标对应一颗 BoundingSphere。原 `CullingTargetBehaviour` 读取 GameObject.position 和配置 radius，不自动使用真实 Renderer bounds 或缩放（CullingTargetBehaviour.cs:141–145）；无组时 IsVisible 返回 true（:125–127）。不要把未注册状态当已剔除。
- Key 是 int，None=-1，static groups 数组长度16；同 key 启用两组抛异常（Proxy:31–34、155–173；Key:27–67）。GetGroup 只检查 >=0，直接索引，因此非法 >=16 的 key 未防护（Proxy:346–348）。诊断未设置 key，直接持有组引用而非使用全局表。

### 3.2 移动与剔除时序流程图

```mermaid
flowchart TD
  A["ICullingTarget.Add/Remove 入队"] --> B{"EveryUpdate 或显式 UpdateTargets"}
  B -->|执行| C["有变化才重建成员和动态索引"]
  C --> D["SetBoundingSphereCount(0)<br/>重新提交数组/计数"]
  B -->|未执行| E["既有成员"]
  D --> E
  E --> F["Update：刷新 Dynamic 索引中的对象"]
  F --> G["实际 Camera 剔除"]
  G --> H{"可见或距离分带改变?"}
  H -->|是| I["事件 index -> 对应 ICullingTarget"]
  I --> J["调用者决定表现或统计"]
  H -->|否| K["不发变化事件，保留状态"]
```

Update 模式 Manual 仅控制目标增删队列的应用，不取消 UpdateDynamicBoundingSphereTransforms（:181–187）。动态索引只对 UnityEngine.Object 且未销毁的目标刷新（:331–338）。纯 C# 动态实现者即使返回 Dynamic 也不符合该判断；若需要逻辑层目标，应明确静态代理+手动刷新（如当前诊断），或自行包装 CullingGroup，不直接假设动态接口生效。

`UpdateDynamicTargets` 在模式改变时重算索引；`UpdateAllBoundingSphereTransforms` 全量重新写数组（:308–326）。IsVisible/GetDistance/IndexOf 使用 List.IndexOf 查目标，查询单个对象的包装层虽是列表搜索，事件 index 则直接定位。成员未应用或已删除时 index=-1，包装未提供防护，不可盲查。

例如相机A拥有球集合 [P,Q,R]，转向前 P可见，下一次相机剔除看到Q，回调中 P->不可见、Q->可见。Vision 不识别玩家生命周期，只传变化。相机关闭后旧可见状态仍有可能保留，不能认为它仍在渲染。Unity CullingGroup 的可见是球的剔除判断，不是最终像素是否真的显示；距离带也不是预加载/回收状态机。包围球只要保守覆盖模型 bounds 可减少漏查，但会产生误入。

### 3.3 边界、显隐与双摄像机

`CullingTargetRenderers` 把回调直接写到 Renderer.enabled；`CullingTargetComponents` 写 Behaviour.enabled；`CullingTargetGameObjects` 写 GameObject.SetActive（各自 :28–43 / :32–46）。它们没有独立生命周期、租约、防抖；把自身对象关闭会连注册一起解除（原源码警告）。在共享表现层不能让两台相机争写全局 Renderer.enabled。可见变化和生命周期真正结束要分开。

```mermaid
sequenceDiagram
  participant A as 主 Camera
  participant P as Preview Camera
  participant M as 主 CullingGroupProxy
  participant V as Preview CullingGroupProxy
  participant R as 独立观察域计数或消费层
  A->>M: 实际剔除
  M->>R: 主事件与状态
  P->>V: 实际剔除
  V->>R: 预览事件与状态
  Note over M,V: 各自球数组和成员状态
  R->>V: 预览关闭后禁用/释放
  Note over R: 清空预览状态，不碰主组
```

图中消费层是设计建议，非 Vision 产品内置资源管理器。每台真实 Camera 应独立组；普通小地图无实时第二相机时不需要开第二组。

## 4. 当前 AOITest 适配器的行为和静态风险

`VisionCullingDiagnostic.Configure` 先 Clear，再创建 primary，传入不同的有效 previewCamera 时另建一组（:74–87）。`Sphere` 实现 ICullingTarget.Static、保存 BoundingSphere，状态变化 closure 更新每 Observer.Visible/Transitions；多个 sphere 之和是上一轮相机剔除的可见计数（:18–47、108–138）。组配置 Manual 更新、以该 Camera Transform 为 reference、单阈值 Infinity，故当前 Demo **不提供三距离带**。UpdateSubjects 在数量改变时重新 Configure，否则更新每组球、显式 UpdateAllBoundingSphereTransforms（:91–106、140–153）。关闭 Clear 先禁用子对象再 Destroy，Group OnDestroy Dispose native CullingGroup 和动态临时数组（:155–174；Proxy:175–179）。

**发现一条尚未运行确认的实际集成缺口：**
`AoiDemo.UI.cs:127–152` 的 ToggleVision 只在 visionSpheres 为 null 时用 entities.Center、frustumBounds.extents.magnitude 构造一次快照，Configure 传 preview=null。全 AOITest 搜索 UpdateSubjects，只有定义及 README，并无移动后调用位置。因此此版 UI Vision 诊断开启后，实体自身移动不会自动刷新球，开关重启也可能沿用旧数组（RebuildWorld 会置空）。相机移动仍依原有球自动更新。不可拿当前 Vision 的动态计数作为动态 AOI 真值。建议每个真实 subject 更新批次刷新对应逻辑球；先明确 ID 顺序及身份变化时 Configure 的重建边界，再补测试。没有修改代码。

## 5. 复杂度与历史验证

令 N=每组目标数，D=动态索引数，A/R=此轮待加/删数量，M=相机数，E=实际回调数。均为包装层静态推导：
- Add/Remove：HashSet 平均 O(1)；UpdateTargets 删除 List 的逐项 Remove O(R*N)，追加 A 后如有变化更新全量 O(N+A)，新球数组容量约 N 的 2 次幂（最小16），有时重新分配，并重建动态索引。
- 每帧 Dynamic sphere 刷新 O(D)，全量手动刷新 O(N)，各观察域独立，总量随 M 增长；事件转发及计数每条 O(1)。单 IsVisible/GetDistance 是 List.IndexOf，O(N)。
- Native CullingGroup 算法、内部并行和复杂度不在该开源包装源码中，不声称其为 O(logN)、GPU 或任意确定耗时；需要实测。
- 原库历史 Metal 实际相机隔离 PlayMode 4/4，2022.3.62f3c1：locked 主 mask1 预览0（render2/0）；yaw主2；独立预览主2、预览4（render6/2）；关闭预览后 render8/2，不继续渲染但旧 preview mask4仍保留。具体 callbacks见证据。其目的是证明实际引擎可见关系，不测 AOI 滞回、资源、内存或生产 SRP。
- 2026-12-21 六算法 5400帧测的是共同空间候选/分类路径，Vision 未注册下拉且不进入排名。同一测试不能据此得 Vision 性能指标。当前 Demo 开关及动态球刷新暂无实际回归。
- 建议：Vision 作为空间判定之外的可选独立真实相机诊断。Project3D 主体保守 XZ/三维 Bounds 同帧求解，用其校查可见集合；不要由下一次 CullingGroup 状态事件独自决定首次加载，避免本帧漏屏；预览关闭明确清状态；实际生命周期仍由 Entity/FX handle 管控。

## 6. 源代码 / 证据索引

- `Packages/com.mackysoft.vision/Runtime/CullingGroupProxy.cs:29–63,87–117,137–187,211–300,308–369`；`ICullingTarget.cs:8–54`；`CullingTargetBehaviour.cs:38–75,90–145`；`VisionSettings.cs:13–43`；`CullingGroupKey.cs:27–67`；`Runtime/Utilities/CullingTarget*.cs`。
- `Assets/AOITest/TestVision/VisionCullingDiagnostic.cs:18–174`；`Core/AoiDemo.UI.cs:69–76,127–152`；`Core/AoiDemo.cs:292–299`。
- `Reference/TestVision/Previous-Mac-Metal-Results.txt`、`RegressionSource/VisionCameraProbe.cs.txt`、`Vision-1.2.1-a4432d4-Unity-Test-Source.tar.gz` 及 hash 清单；`Docs/LibraryResearch/20261219/AOI-Vision-Results.txt`。
- [Unity 官方手册](https://docs.unity3d.com/2022.3/Documentation/Manual/CullingGroupAPI.html)；[原始 Vision](https://github.com/mackysoft/Vision/tree/a4432d41e3582a039cfb2e66070531a2a014120f)。未验证目标平台/动态 UI/生产相机，不能标为已交付的生产 AOI。
