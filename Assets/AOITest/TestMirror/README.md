# TestMirror
- 固定版 ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8，MIT；原文件 `Vendor/Grid2D.cs` Git blob `d55771357de4434f362dc78ceafa621d3246e0b2`。
- 下拉项 Mirror Grid2D (rectangular adapter)：适配以 32m 方格记录物体中心；按最大 X/Z 半尺寸保守扩张查询范围，非重叠的 3×3 片区调用真实上游 Grid2D，再做 Unity Bounds 相交判断。扫描成本估计超过物体数量、或整数格边界时转连续线扫。
- 32m、按半尺寸扩张、矩形切块与全扫保护是本项目适配，不是 Mirror 自带。原方法只查邻格，不具备稳态缓冲或相机渲染功能。旧隔离 Unity 测试只验原始 Grid2D，不证明此适配或 40k 表现。
