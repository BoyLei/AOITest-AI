# 阿福独立互审记录｜2026-12-21
审阅对象：彪子4篇、狗子4篇、旺财4篇，共12篇；与本人三篇隔离。基线 AOITest 879f3fd；固定上游见各报告。以下为静态代码、公开 API 与现存测试证据复核，不是重新跑 Unity。三类图均检查事实关系和分支含义，未执行 Mermaid renderer，因此不将语法渲染计为通过。结论中的“静态通过”仅限报告证据范围，不是最终验收。

| 文件 | 代码/契约核查 | 结论 |
|---|---|---|
| 01-Linear.md | AoiRegistry.cs 59–93 Build/Update 仅持 Bounds[]，Query 扫描；SelectedAoi.cs 69–169 query/epoch/分类；AoiDemo.cs 458–555 motion、index、lease、frustum、Publish；EntityData.cs 55–135 ID | **小修**：设计图“只在 zone 改变时更新表现”应限定颜色/状态，Publish 仍每帧同步渲染位置。真实算法与数据正确。 |
| 02-XZFixedGrid.md | AoiRegistry.cs 98–228 多格闭区间登记，Update 遍历全 N，对旧新格差分；List.Remove 有桶内线性成本，未自动清除空桶，Query epoch 去重 | **小修**：强调 max 在格界时保守纳入相邻格；epoch 回绕会 O(N) 清表。核心机制、实测正确。 |
| 03-MirrorGrid2D.md | TestMirror/MirrorGridCandidate.cs 13–134：32m 单中心、最大 extents 扩粗筛、首次跨格全量重建、3x3 组覆盖；Vendor/Grid2D.cs 真正 struct、Dictionary<Vector2Int,HashSet<T>>、九邻域、ClearNonAlloc 保留桶 | 静态通过；不能把本地矩形适配归于原网络观察者实现；已明确这一点。 |
| 04-SpaceHash2.md | 固定原始 hash2.cs blob 本地 git hash-object=7d58ab54b2a575de7de515ef2e2e6e37be203aff；18–65 数组/池、67–189 Has/GetOne/ring，191–261 列表/排序，277 等距比较器不返回0，279–298 池/索引 | 静态通过；保留等距拒绝或异常仅风险、非运行定义。历史52/52与 Unity 未接入界线准确；不可直接给性能排名。 |
| FishNet.md | DistanceCondition.cs 21–104：Awake、setter、平方距离 <=；历史网络合成日志14/14为多库合计，无传输/渲染，未融入六算法 | 静态通过；网络 observer 条件不等于客户端空间索引，零翻转证据边界准确。 |
| Mirage.md | NetworkProximityChecker.cs 22–100：10默认、1s、strict <、ForceHidden early return 不清集合、认证与 identity 条件，无本地 slice owner 例外 | 静态通过；不能以此断言完整框架其他位置无 owner 规则；报告已经限定本地代码。 |
| UnityNetcodeEntities.md | Reference/TestUnityNetcodeEntities 固定 UpdateConnectionPositionSystem.cs.txt，9–25 ServerSimulation 查询，28–59 单例/分区标志，61–73 添加坐标组件与 OnDestroy；示例角色固定默认零，实际项目要每帧更新 | 静态通过；6.7 beta/Netcode7.2 不兼容当前 Unity 的验证范围，1.0 官方说明非7.2内部源码已明确。 |
| CloudwuAoi.md | 固定 aoi.c L325–363 update，L372–399 hot，L414–432 四组，L435–477 三组合，阈值 strict <10 >20、无 Enter/Leave 集；历史13/13原生非Unity | **实质修订**：set_push 初始复制 int mode=obj->mode，两个分支使用局部快照，因此 wm 同时进 watcher_move 和 marker_move，非清 obj->mode 后落静态；删除该错误风险及相关图文。已通知作者。 |
| Roost.md | https://pkg.go.dev/github.com/tjbdwanghaibo/roost-kit@v1.12.6/spatial 公共声明 InterestConfig/Manager/Cluster，公开契约明确 serial manager、旧新邻域、净差量、cap不是实时最近K、半开Rect | API级通过（非源码实现复核）。建议改为固定版本链接而非默认latest；补 Leave 的 Band=-1 以及 RemoveObserver/Subject 都发 Leave 契约。 |
| KBEngine.md | GitHub固定 witness.cpp 277–471 blob bd3bf40151a3f08f8479144bcb28be773c3897e4、range_trigger.cpp 123–263：外进忽略、内出忽略、外出 pending；轴组合而非圆（Y可选）；pending 重入真实可能先发离开再入 | 静态通过；双阈值与网络 pending 不混同。历史V8谓词不属于原库测试，报告界线明确。 |
| LegendsOfHeroes.md | 固定 AOIHelper.cs 7–39，AOIManagerComponentSystem.cs 7–180、AOIEntitySystem.cs 49–180；玩家 leaveR+1、方形两集合、跨格差集并 Swap，EnterSight phase+去重+check，LeaveSight 先移双向关系再有效观察者发事件 | 静态通过；特别注意坐标 (int)(x*1000)/CellSize 为截断不是 floor，跨负轴语义不同，报告已明确保留。 |
| Luanti.md | 固定 activeobjectmgr.cpp 144+，serverenvironment.cpp 1226–1298、server.cpp 2244–2320：Added枚举全部m_active_objects（尽管有空间索引），Removed仅已知set；玩家半径0不限，双方距离同阈值，gone flag区分；组包过程中 known set 更新，随后 Send | 静态通过；组包中先修改 known set，再 Send；不能推断客户端已收到。 |

## 统一实测交叉核算
独立逐行读取 CombinedSamples.csv 5400行，重算每条 Core=Index_update+Query+Mark+Classify，浮点差<1e-8；按移动比例/算法分组并用 nearest-rank P95/P99，以下数据与三篇报告 3位小数一致。100%各540帧，0/10%各180帧。

|算法|0%均值/P95/P99 ms|10%均值/P95/P99 ms|100%均值/P95/P99 ms|
|---|---|---|---|
|Linear|0.6233/0.6583/0.6722|0.6178/0.6577/0.6948|0.6234/0.6605/0.7017|
|FixedGrid|0.1314/0.1449/0.1789|1.6919/1.7629/1.8131|1.7454/1.8459/1.8915|
|Mirror|0.5182/0.5623/0.5821|2.1768/2.8188/2.9601|2.3234/2.4741/2.5633|

未复跑Unity，非硬件普适排名；服务端/原生/API-only库无可比性能数字。

## 初稿复核状态
已回读作者修订：Linear 图/正文明确状态颜色与 Publish 位置独立；FixedGrid max 保守纳入相邻格、epoch 上限清表；Cloudwu 清楚局部快照及双角色移动组，伪码与流程一致；Roost 固定链接、Leave=-1 及 remove 事件已补；Luanti 已补 known 非送达。无残留上述阻断项。未以第三方作者名义改动任何报告。

## 最终冻结文件审查回执

| 文件 | SHA256 | 阿福复核结论 |
|---|---|---|
| 01-Linear.md | fdc27796b6a4d739e4a3caeff2810d365417141636312fe030d020de691f2500 | 静态报告通过，非新增实测 |
| 02-XZFixedGrid.md | a52b5c3272efdb2ae815c8886c193b7b0e330e2d35419c7c155b211029d9479d | 静态报告通过，非新增实测 |
| 03-MirrorGrid2D.md | afd0871841ee799570c9c3a94a41896d67e22eecbefbf13f3bfb0b72635ba9fe | 静态报告通过，非新增实测 |
| 04-SpaceHash2.md | 621c1bec98a7b7fcb599b37413ea4a323de113d27b7ff3bc06b46bf670293b89 | 静态报告通过，非新增实测 |
| FishNet.md | c4b5312fed85a1feb91fd32a214c1f5e64e0d618febec0d10475590597a5f65e | 静态报告通过，非新增实测 |
| Mirage.md | 4d73e76d4072a5113ae3f506b075b0fed18a71157e6426a7ad084e28c1e7aa56 | 静态报告通过，非新增实测 |
| UnityNetcodeEntities.md | a71e60d5517318f7a3a0847f41fcff1905c35fa3cfd7283287f69011afe5f002 | 静态报告通过，非新增实测 |
| CloudwuAoi.md | 502f03a9b50dcf1f5c55803324d3179213c9428fde5de6dfd0cbd4f3f4ad938c | 静态报告通过，非新增实测 |
| Roost.md | fe921974983052c1de559b2144e62133dccffa320f9131605ccf573fa0cd7b1e | API级通过，源码/运行不可验证 |
| KBEngine.md | fe31aa663919d71775c030d2c7cab2faed0d7cd819ee560d05375756305ea831 | 静态报告通过，非新增实测 |
| LegendsOfHeroes.md | d893eb5ebd67534b914ca673f4ffb2705ffdddacc52a00c64792cdc058c750e9 | 静态报告通过，非新增实测 |
| Luanti.md | 7d367f41b016eb5e853198a5d9a6a361407d2942205a7c7fe31fa1e558a93b07 | 静态报告通过，非新增实测 |
