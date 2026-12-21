# 主实现变更（彪子）
预检 CURRENT digest 480a8ceed6b6f576；读取全局入口、项目 AGENTS、CSharp/Unity/ExecutionWorkflow；基线 capture /tmp/AOILifecycleBaseline.json，规则 G-01..G-07。

- EntityData.cs / EntityCatalog：固定逻辑槽位、active状态、存活数、单调递增 long EntityId（单个世界内），按预期ID注销，重生回原格；整个世界显式参数重建时释放旧目录/索引/租约后新建，不跨世界复用ID。
- EntityLifecycle.cs：按独立 System.Random seed 与实际模拟步进驱动每活实体每秒死亡危险率 p=1-exp(-rate*dt)；随机均匀延迟、计数、同帧同槽不会既死又复活。关闭时停止新死亡且继续履行已有重生时间；全部恢复后停止扫描，累计计数保留。修改 seed 触发一次明确世界重置。默认 .03/s、1–5秒，可调。有界循环移动在出生格内，不能外推任意点重生。
- IActiveAoiCandidate / SelectedAoi：保持原全活 API，新增稳定 Bounds 与活动 mask 双缓冲契约。Linear activeSlots 密集列表＋swap-back，查询只扫描活槽；Update 仍逐槽比较。XZ FixedGrid / Horizon 真实撤销和恢复桶；两个 octree 真实原库 Remove/Add；Mirror 原库无逐项 remove，实际成员变化或跨格触发一轮 ClearNonAlloc/Populate；未改 Vendor。仍逐槽扫描，非稀疏事件队列。
- CapsuleLeases：MoveDynamic 跟踪活动状态和实体ID，死亡回收，重生重新借用；同一帧手动替换已有实体身份也会先释放再租用。原格上半径与运动受控，容量推导依旧有效。
- AoiDemo.cs/UI：帧入口合并事件→索引→租约→分类→发布；即便运动关闭仍登记生命变化。Inspector 新开关/seed/rate/delay，操作面板 alive/dead/deaths/respawns。Vision在生命周期启用或仍有死者期间隔离，不冒充有效；开关关闭且全部复活后允许重启并重新取球（原有运动球诊断不同步风险仍未解决）。算法与渲染切换保持旧逻辑。
- AoiDemo.Benchmark.cs：仅修实时性能面板 Index_update_ms 与 CPU_total_ms 的读取（无事件归0），原基准仍全活、参数与数据格式保持原样。格式规范化不改变算法/运行步骤。
- Unity 新脚本配套 .meta。未触及 Vendor/Reference、Project3D、项目旧研究报告、场景、用户文档；无 Git 提交/推送。

局部静态证据：按13个本轮自有C#文件复制到隔离见证目录运行项目 Roslyn CSharpStyleGate --fix，仅回写本人范围，复查13文件0违规；git diff --check通过。首次全项目检查在其他助手正在写入的文件中报格式，交相应负责人修；不记整体通过。实际行为、全量回归与性能需由独立测试人员及阿飞验证。

全项目复跑：35 文件、3 违规（AoiPerformanceStats.cs、EntityMotion.cs、AoiMovingBenchmarkEditor.cs 的格式），这三个文件 SHA256 工作树均严格等于 HEAD，属于基线，不是本轮新增。未改无关代码，也不将全项目检查称为通过。
