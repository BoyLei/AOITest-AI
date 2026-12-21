# AOITest Scene 实体真实包围盒可视化
作者：彪子。独立云端实现，基线 BoyLei/AOITest-AI 224cebf。最新需求为主节点附近/全部活体，非租约筛选。
## 调用链和职责
`AoiDemoInspector` 的非序列化诊断开关 → `AoiEntityBoundsGizmo.Configure` → SceneView.duringSceneGui（仅启用时订阅，Repaint限定）→ `AoiDemo.CopySceneBounds` → `EntityCatalog.IsAlive / EntityData.Bounds` → `Handles.DrawWireCube`。
- 总开关默认关闭，不进入每次绘制回调，也不存在运行帧额外实体扫描。开启默认近处：主节点XZ圆，半径30m，可调1–500m。关闭近处选项为全部活体，包含无表现租约的实体，不设静默截断；用户显式选择全部显示，可能拖慢Scene。关闭总开关重置轻量范围，半径保留本次编辑器会话设置。
- 读取逻辑真实 AABB：center=Position+(0,Height/2,0)，size=(2Radius,Height,2Radius)，不限呈现后端/Collider/Renderer；不依赖 frustumBounds 快照、租约槽或影子数据。松散索引Fat不是本功能。
- 近处判断对象真实AABB投影至XZ与主节点圆相交，需要的平方距离为 dx²+dz²，其中 dx=max(0,minX-centerX,centerX-maxX)，dz同理。Boss中心在外但边界进入范围仍绘制；近处筛选仅减少线框，不替代AOI三态，不控制任何加载/生命周期。仅显式开启时逐槽扫描，其开销不得归到AOI算法。
- 目录未初始化、非PlayMode、目标禁用、重建或既有 benchmark/测试 probe/smoke 时跳过；选择其他节点不清除诊断目标，一个新显式目标会替代旧目标。默认关闭时无Scene/PlayMode订阅；重复开启先解绑再订阅；关闭、PlayMode退出或目标消失时解绑，清除采样列表。
- 真实尺寸与位置每次 Scene 重绘重新读取；不使用 GameObject，不修改资源、索引、实体、租约或序列化场景。Handles.color/matrix 恢复，即使绘制抛异常。Game视图无Scene GUI回调。
- 不包括 FatBounds、遮挡、像素判定；Fat后续不得用实际AABB简单膨胀冒充真实索引。EditMode无权威运行目录，故禁用开关、不伪造静态实体。
- 当前已关闭旧场景对象的外部测试不会绘制旧 target；独立性能基准不自动成为显式诊断对象。正常用户手动开启调试后 Scene 额外渲染成本仍存在，请关闭后比较性能。
