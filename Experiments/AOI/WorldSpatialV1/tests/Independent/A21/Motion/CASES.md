# A21 Motion 独立分包用例说明

- 被验：A21 本地提交 320b3ada40b648ef4e0741a013a6e03e55a81059，产品 18 个 .cs 与 HEAD 逐项同版（evidence/product-hash-check.txt BAD=0）。
- 黑盒：仅用 A21 公开 WorldFrameDriver/WorldCampaignCatalog 与 A24 PublicAoiWorld 公共入口；真值由固定输入与合同从零推导，不调用产品内部算法。
- 正常档：`dotnet run --project Independent.csproj -c Release`，退出 0；19 用例、29489 断言、102 真实帧。
- 负控：`-- --fault <name>`（四类），退出 3 且 RED_HIT 命中指定断言；撤除后正常档全绿。

## 固定 campaign

- motion × Reference/FishMMO：33 帧/臂；campaignHash e2a58abd...；framesHash dfdecfe5... / a52c1b4b...；providerId reference-deadline-m1 / fishmmo-timerwheel-1155a0dee2f9。
- joint × Reference/FishMMO：18 帧/臂；campaignHash e60a9152...；framesHash f5f38769... / b8a0067f...。
- fixtureHash 1e37d9fd...0cbc3，与 J/dsf-A21-report.md 同版。
- 每帧核对：坐标/朝向/形状/Pose 与 ShapeVersion、计划与修订、G 精确集合、路由、证书签发/到期/时长、预约到期/修订与重签、观察者区带与 Visible/Preload、桶成员、回调净差组合、版本与诊断计数、provider kind/id。

## 补充公开场景

- M01_TRAJECTORY_CONTINUATION：1→1.5(100ms)→2(200ms)→改签 rev2→2.5(300ms)→反向 rev3→2(400ms)；不回到 1 或旧目标；证内 pose-only、证外边界重签；反向最早触边 700。
- M02_WINDOW_ZERO_CHECK_AND_REVERSE：12 帧窗口内移动零重查/零预测/零发证/零版本；200 到期重签；反向 rev2 新证 450 且不误迁桶。
- M03_EDGE_AND_PLAN_LIMIT：前缘 100ms 触边（非中心 200ms）、99ms 未到期、100ms 重核重签；45ms 计划余期在 44 未到期、45 到期无窗口、保留计划记录与覆盖格。
- M03_DIRECTION_AND_ZERO_AXIS：对角双轴最早 175ms；负方向/负坐标 20ms；零 X 轴由 Z 轴与区域上限 200 决定。
- M06_REGION_LIMITS_AND_EARLIER：区域最严格上限 200/300/500 分别约束可见/预载/外部；更早区域 100 严于计划 4000 与世界 1000。
- M04_ACTUAL_CROSSING：预测触边后真跨，只按新旧集合差发布一次，撤旧计划/证书/票。
- M04_PLAN_STOP_NO_MIGRATION：45ms 停住，到期不自动迁桶、预测未登记格保持空。
- M04_REVOKE_AND_RECOMPUTE：提前转向撤旧证并按新方向重算（240 非旧 200）；失效清计划/证/票；尺寸变大清证并重建 9 格。
- M05_MULTI_CELL_CROSSING：5m 盒多格覆盖前缘 750ms，重核后 760 真跨界按实际 4 格发布、旧计划撤销。
- M05_REVERSE_COVERAGE_RESET：跨到右格后反向、到期重签、再回左跨界重建 4 格；只保留当前真实覆盖，不累加历史路径。
- M06_SCHEDULE_FAIRNESS_TWO_PROVIDERS：Reference/FishMMO 各跑 80 甲/200 乙/改签 260；各时刻只到期应到者；两 provider id 不同但结果与诊断一致。
- M06_SIMULTANEOUS_CLOCK_SKIP_WAKE：同刻双实体同批处理；重复 Tick Unchanged 不重投；倒退拒绝；空帧不重投；跳时 500 处理积压并按 500 重签；零速停放无票，启动后可靠唤醒并 pose-only。
- M06_OLD_TICKET_REARM：40ms 改签后旧 200 票不回放，只按新 240 执行。
- M06_SAME_SLOT_REBIRTH：死亡同槽新世代句柄，旧票不触发、旧柄写/删/运动全拒，新代独立重签 400/600。
- M06_TWO_WORLD_ISOLATION：双世界同脚本状态/期限/版本一致，写入单边不串扰。

## 故障负控（测试侧注入，不改产品）

- fault-drop-boundary-cell（漏报跨界新格）→ MOTION.Reference.FIXED.EDGE.CROSS.CELLS
- fault-center-threshold（错真值：用中心而非前缘算触边）→ MOTION.Reference.FIXED.EDGE.DUE.100
- fault-zone-miss（区带漏报）→ MOTION.Reference.FIXED.EDGE.ZONE.EAST
- fault-provider-fallback（静默不回退）→ MOTION.Reference.FIXED.FALLBACK.REFERENCE
- 注入层说明：前三者仅改测试观察值或期望真值，后者仅改测试读取的 provider kind；不改任何产品代码或产品输入。

## 本包 F/M/O 覆盖

- M01 轨迹续接、M02 留 A/只扩 A、M03 最早触边、M04 三种实际结果、M05 多格/对角/负轴/零轴（不连通洞登记确认无公开入口，未冒充已测）、M06 调度公平与过期（80/200/260、100/45ms、旧票/迟到/积压/跳时/重发/静止唤醒）、M06-M3 两真实 provider 与事务 Abort/回放（固定 motion 140/150、joint 220/260）。
- joint 跨域清单（本包主责）：actor 到期 200/后到期越轨样本 220/重签 240/连续轨迹与最终对账；rotator 转向 120 与形状 160 撤证；large 覆盖迁移 100 与死亡同槽重生 280 旧代；batch Commit 260 单版本；Fallback 320 保留期限。静态查询/观测者纯归约/精判属于其他分包主责，本包不重复计。
