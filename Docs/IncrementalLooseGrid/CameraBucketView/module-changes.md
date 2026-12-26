# 变更回执｜彪子
合入前 HEAD 224cebf；隔离基线11个原有源/Shader SHA全部一致，Git工作树仅含既有未跟踪中断历史记录（保留）。CURRENT 全局入口 46b2cb8320e73cfd，Git change_gate capture已执行。冻结10C#+2shader、新CameraBucketInterest.cs.meta与强子2 Editor测试+meta在同窗口写入。实际主工程12项源文件SHA全部与 draft-SHA256.txt 一致，git diff --check通过。旧141组性能证据、研究、Vendor/Project3D、用户修改均未改。

- 新 QueryBucketMembers 与旧 Query 函数体完全独立，双层登记格/虚拟粗层/巨大范围闭区间数学相交。
- SelectedAoi维护真实实体高度包围（单调保守扩大）与相机模式死亡事件记录；CameraBucketInterest 将有限相机8角12边裁剪到高度带后粗格查询，Inside优先Preview，精确 RefreshExact 隔离且默认不执行。地图死槽通过事件清灰，不全局扫描。
- CapsuleLeases 新相机模式按目标集合、每帧额度、容量、outside hold 管理；Preview模拟预取（无创建），隐藏后超时/压力回收；加载资格与precise切换独立。旧租约路径保持原契约，额外outsideSince数组仅新模式懒分配。
- AoiDemo实时第7候选新模式；Inspector默认preciseFrustum=false、预算可调；旧六/ParameterProbe/legacy smoke/历史benchmark不变。GO/Pooled/GPU使用同一slot/渲染授权；GPU新分支state来自slot.w而非出生格纹理，旧shader模式保留。真实Boss高度/半径表现非本轮能力。
- 新UI单列粗格/三态耗时、精确平面N/A或缓存计数、实际租约预算、创建等待+容量等待、模拟预取；旧玩家圆/creation圆和minimap fringe在新模式隐藏，地图是区域历史调试，不冒充实时活体占位。
- 当前粒度为权威Revision或相机矩阵变化触发粗查询，尚未拆分membership revision优化；性能报告不可宣称全部静止逻辑/表现纯增量。

12个本轮C#（10主源+2独立测试）范围化项目Roslyn StyleGate 0违规。采用真实Unity2022.3.62f3c1最新七算法编译RSP C#9编译，Runtime/Editor均exit0、0错误警告，证据 Artifacts/CameraBucketView-20261222/Compile/。这不是实机shader/像素或性能验证，等待唯一现有Editor串行测试。未提交Git。
