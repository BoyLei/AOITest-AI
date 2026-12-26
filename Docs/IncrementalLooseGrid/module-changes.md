# 增量松散双层XZ网格模块变更（彪子）
2026-12-21 23:36（UTC+8），用户授权后单批合入。在既有动态生命周期工作完成（旧六算法36/36 PASS）后进行；项目现有修改、未提交研究报告、Vendor均保留。
- 7个主源：AoiDemo.cs；AoiDemo.Benchmark.cs；AoiRegistry.cs；EntityData.cs；EntityMotion.cs；SelectedAoi.cs；IncrementalLooseGridCandidate.cs（附新meta）。真实当前工作树对隔离冻结稿逐个diff，只有本轮范围内的差异；七个SHA256回读一致见 Integration-SHA256.txt。
- 候选新增双层固定世界XZ格，细格可调，粗格4倍对齐；真实Bounds、fat松散覆盖、同slot事件去重、稳定代次和删除墓碑、桶slot swapback、细/粗/大对象唯一层。尺寸缩小跨降级阈值才允许fat内重打包；纯Y变化只刷新真实Bounds。
- 目录同步 Changed、Revision、checked身份setter；SelectedAoi只在新算法模式订阅，直接事件，不扫静止；切换或重建维护真实位置，旧候选必要时兼容快照。原六索引及视域分类保留；默认追加第7个，legacy smoke与旧回归仍六个。
- 主运行令外部事件在静止相机也触发索引/租约/Publish；LateUpdate补提交，销毁/重建解除订阅。旧表现对Boss尺寸与视锥边缘限制见next-round。
- 强子独立三个测试脚本及meta同步入 Assets/Editor/AOITest，源码计划和隔离历史证据留在本目录。未修改生产Vendor、Project3D、旧研究报告；未Git提交。
- 新源码与测试使用真实Unity 2022.3.62f3c1 Editor托管引用、C#9 Roslyn静态编译；Runtime和Editor均exit0，0错误/警告。证据 Artifacts/IncrementalLooseGrid-20261222/Compile/（编译RSP、Runtime.txt、Editor.txt）。这不是Unity运行回归。
- 全局入口预检 CURRENT digest 46b2cb8320e73cfd，读取当前Unity规则；Git baseline capture已执行。通用 change_gate 对旧dirty文件默认禁止写入，而此轮明确授权修改本团队上一轮尚未提交的6个生产文件，故采用逐文件预期隔离diff/SHA及项目自研范围StyleGate，不将通用门禁误报为通过。
