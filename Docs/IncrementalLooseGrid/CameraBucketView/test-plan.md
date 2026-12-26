# 专项验收（待独立测试）
1 QueryBucketMembers 独立格oracle：同格实际Bounds不相交仍命中；负坐标闭边、fat跨格、不同层去重、大对象虚拟粗范围相交、巨型查询fallback同登记格语义；旧Query仍严格3D真实Bounds。
2 真实Camera 8角12边投影覆盖：斜俯视/FOV/高度/旋转/负位置和有限far；Boss中心离界但实际Bounds入frustum，新候选应包含，精确开关仅改变显示；camera不移动而Bounds变大/变小也刷新。
3 Inside优先于Preview、Preview预算/缓存上限且零新租约；粗/精toggle前后相同Inside/Preview集合、Desired、Slot和相同Authority EntityId；显示授权改变，物理相机本身仍裁剪屏幕外几何。
4 容量不足、每帧新租约预算、同帧两次Evaluate（共享budget）、隐藏后超时和预算提前回收、死亡/重生代次，静止仍定期处理保留；GO、GPU和PooledMesh共享掩码，新shader应实机验证编译及显示。真实尺寸渲染仍旧限制。
5 旧AoiDemo parameter probe/smoke、旧linear/native六算法query benchmark和新7算法性能基准不使用粗显示；逐项旧回归，独立现有Unity串行（目前禁止运行）。
