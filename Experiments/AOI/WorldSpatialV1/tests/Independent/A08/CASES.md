# A08 独立黑盒验收｜A 抗抖与有界扩展（M02/M04/M05）

- 执行方：独立测试方（非作者 dsf-A15；HYF 额度耗尽由用户授权转派）。产品：`Experiments/AOI/WorldSpatialV1/DynamicBackend/FatRegion`，真实调用 `FatRegionBackend`/`FatCoverageRules`/`OnDemandGeometry`/`CellMembershipIndex`；未改产品、契约、他卡、独立测试基线或门禁。
- 最短调用链：`Independent.csproj` → `Program.Main`（固定手算场景 + 独立几何/格集合预言机）→ 真实 A08 公共入口 `Register/ApplyMotion/ApplyActual/InvalidateMotion/Remove/TryGetSnapshot/IsReservationCurrent` 与 `FatCoverageRules.IsBoxCovered`；独立预言机只用自写四元数/形状包围盒、闭区间格映射、扫掠与集合真值，不调用产品 `ShapeGeometry` 或产品格映射函数做期望。
- 证据文件：`evidence/assertions.jsonl.gz`（正常档）、`evidence/none.jsonl.gz`、6 个负控 `evidence/<fault>.jsonl.gz`、`evidence/receipt.json`、`evidence/negative.json`、`evidence/source.sha256`、`evidence/build.log`、`evidence/style-gate.txt`；版本/套件哈希见 `binding.json`/`SUITE.sha256`/`RELEASE.sha256`。

## 用例与独立真值

| 组 | 场景与独立手算真值 |
| --- | --- |
| 证明单元与洞 | `FatCoverageRules.CellsForBox` 闭区间 [4,20]²/8m 必为 9 格 `(0..2,0..2)`；闭边界 max=8 包含下一格；负边界 [-8,0]² 为 `(-1..0,-1..0)` 四格、-16 精确落在 (-2,-2)；`IsBoxCovered` 仅逐格完整集合为真：3×3 含中心洞/角洞、空集、错层、非法边界/层/宽度均保守拒绝，不含洞的局部候选为真。洞入口为显式不完全集合证明单元，不声称动态公开路径造洞。 |
| 独立几何与登记 | Box/旋转带局部中心 Box/Sphere/Capsule 的独立紧致 B 与 A=Expand(B,0.25) 对照产品快照；含 +90°Y 后中心 (10,0,-1)、负格 (-1,0) 与跨格核对；真实格集合逐点等于手算 `floor(min/w)..floor(max/w)`；BodyBuild 恒 0。 |
| M02 留在 A/只扩 A | P⊆A：12 帧 @60Hz 普通实际值均 Retained、0 Recheck/Rebuild/Expansion、A/G/预约不变；到期 Rechecked 无桶写。P 出 A 但整盒连角都在旧 G 内：Expanded、只改 A、桶 0 写；同计划重复 Unchanged 不重签；同刻/新计划 Contained。 |
| 右扩失败左转仍扩 | 旧 G={x0,x1}：右向扫掠入未登记 x2 被截断到 `SafeUpperCoordinate(1)=nextdown(16)`，A 右界不变 G、0 桶写、due=(16-10.5)/30=183；转向左后新 P 使整盒 [5.5,nextdown(16)] 被旧 G 完全覆盖，Expanded 到左侧 5.5 且保留右侧已扩边界，旧预约失效、0 桶写。 |
| B 出 A 未必换格 | 实际 B [5.8,6.8] 移出旧 A [3.25,4.75] 但仍在 G cell0：Rechecked、A 更新为带余量 [5.55,7.05]、G/桶零写、Recheck 仅 1、旧预约重签；new due=now+200。 |
| M04 真跨/停住/失效 | 真跳 x=12：只按真实目标 {cell1} 与旧 {cell0} 差量写（+1/-1），A 局部重置；预测右跨 due=125 后 45ms 停住仍 cell0：到期 Rechecked、0 桶写、旧预约失效新 due=205、cell1 从未入桶；尺寸 1→2 与 Y 180° 朝向变化立即清计划/失效预约、按新几何重算 A 且 G 不变；预告 due 只作唤醒。 |
| M05 预测第二格实际第三格 | cell0 右向 v=20 预测入 cell1：Truncated 到 nextdown(8)、due=(8-7.5)/20*1000=25、cell1 0 成员；旧预约失效后实际跳 x=20（cell2）：只移除 cell0/新增 cell2（+1/-1，Version=2，cell1 始终 0），A=[19.25,20.75]，BodyBuild=0。 |
| M05 对角/零轴/负轴 | 对角 v=(10,10) 两轴同时触边 due=50；零 x 轴 v=(0,4) 仅 z 边界 due=125 且 A x 不动；零速度 Contained due=200；负轴 v=-20 左扩截断到 -8.0、due=175，实际跳至 cell(-2) 重建后仅登记 (-2,0)，旧 (-1,0) 移除。 |
| M05 连续折返重置 | cell0→1→2→3→1→0→1 每次 Rebuilt 仅 +1/-1 格、A 宽恒为 B.SizeX+2*margin=2.0 且只覆盖当前格，不累积历史路径或历史 A。 |
| 预约失效 | 有效预约重签递增 Revision，旧票 `IsReservationCurrent` 立即 false；`InvalidateMotion` 清计划、A/G/桶不变、due=now、旧票失效；错实体/错 due/错 Revision/已消费票拒绝；shape/orientation 变化使旧票失效。 |
| 失败无半写 | 无效形状/坏姿态/坏计划/错世界/错会话/已存在等拒绝后：Backend 无记录无快照、Membership Version/BucketAdds 不变、无桶成员；预置旧世代占用同槽时新代 Register 为 MembershipRejected 且旧成员/桶不变；无效 Apply/Motion/Invalidate 不改快照/预约；Remove 清桶并幂等拒绝重复/错句柄。 |
| 关闭扩展回退 | InstantaneousOnly 或已过期计划返回 NoGuaranteedMotion、A/G 不变、due=now；随后真实跳到 cell2 只按实际覆盖 Rebuilt 登记 cell2，预测 cell1 不入桶，BodyBuild 恒 0。 |

## 可撤故障负控（测试侧注入，正常档全部直调真实产品）

| fault | 注入症状（仅测试侧包装/断言调用，不改产品） | 指定必红断言 |
| --- | --- | --- |
| hole-bbox | 证明包装把含洞显式集合按外接矩形接受 | `M05.hole.fullBoxRejected` |
| expand-through-gap | 右扩失败场景后向真实 Membership 追加多写未登记格 cell2 | `M02.rightBlocked.cell2NotMember` |
| stale-reservation | 旧预约当前性查询返回 true | `reservation.oldInvalid` |
| predict-second-bucket | 实际跳第三格后向真实 Membership 追加预测的第二格 cell1 | `M05.onlyActualThird.cell1Empty` |
| early-stop-migrate | 提前停住到期路径注入未登记 cell1 桶写入 | `M04.earlyStop.cell1Empty` |
| register-half-write | 无效形状登记拒绝后注入 Membership 半写 cell0 | `failure.invalidShape.membershipEmpty` |

- 正常档要求退出码 0、全部断言通过；负控要求退出码 3、指定断言出现在红项且结果行 `targetHit=true`。每个负控从测试侧故障开关撤除后恢复与正常档相同路径。
- 运行方式：`python3 Experiments/AOI/WorldSpatialV1/tests/Independent/A08/run.py --world-root <干净同版工作树> --out <新输出目录>`；直接产物写入指定新目录，本目录 evidence 为其脱敏归档。

## 未验项

- 本卡只验证 FatRegion 模块真实黑盒行为与证明单元；未做 A11/A12/A23 真实调度接线、A21/A24 公共世界/观察者端到端、Unity Editor/PlayMode、性能/GC/耗时。
- 洞用例按 M05/test-design 说明仅走显式不完全集合证明入口；产品动态路径由矩形 G 构建，未声称公开造洞路径已测。
- 负控为测试侧可撤症状注入，不是产品源码变异；Create 内存耗尽/异常回滚与 Remove 提交异常路径未行为验证。
- 未改公共契约、其他卡、作者产品、原基线与门禁；不写 Git。
