# A10 / M02+M04 可信安全时段 — 非作者独立 oracle（HYF-A10-fix1）

目标：黑盒驱动真实 A03 `MovementInputStore`、A05/A06 几何成员、A08 `FatRegionBackend`、A09 `BoundaryPredictor` 与 A10 `SafetyWindowBook`（发行 bc3162b + 追加 b92e2c1），用独立手算时序/边界/状态真值验收，不修改产品、他卡或契约。

## 独立真值与观察口径

- 夹具在 `Fixture.cs` 公开构造真实依赖；`Program.cs` 中期望值由设计 16/13/15、C2 A10/M02/M04、A09 手算边界（499/79）与 A03/A08 文档直接推导，不读取产品内部私有状态。
- **可观察结果**分为三类并分别断言：(1) 公开返回状态/证书/坐标；(2) 公开 A03 发布快照与 A08 快照/预约/计数（`TryGetPublished`、`TryGetSnapshot`、`TryGetReservation`、`Recheck/Rebuild/Expansion/InvalidationCount`、`Membership.Version/Bucket*`）；(3) A10 公开计数（`BoundaryPredictionCount`、`PoseOnly/RecheckSampleCount`）。不把源码走读当运行通过。
- **旧计划是否错误参与重排的实测**：`probe.oldPlanWouldExpand` 在未调用 A10 的对照夹具上直接以旧计划调用 `A08.ApplyActual`，观测到 `FatBounds.MaxX=11.5 / DueTick=1300 / Plan 仍存在 / ExpansionCount +1`；正常 A10 强移路径观测 `FatBounds=[8.5,9.5] / DueTick=300 / Plan=null / ExpansionCount 不变`（`forced.noOldPlanExpansion`），早停/偏离同样观测紧致边界与原预约；故顺序缺陷会被公开可观察量判红，而非仅静态声明。

## 场景覆盖

| 场景 | 手算/时序真值 |
| --- | --- |
| 窗口零判断 | 签发 expires=1000（1s×2m/s 未触 1750 边界由世界上限封顶）；样本 16..300ms 每次 PoseOnly、A03 坐标按 4+2t/1000 更新且 PoseVersion 2+i、A08/B/Membership/BoundaryPrediction 计数与证书全部不变；A08 保留旧 Pose4/pv1；普通属性同步保持证书零检查，tick1000 撤销并 RecheckRequired，再同步 NoCertificate；负时刻/跨世界拒绝 |
| 到期前/恰好/跨帧 | 世界上限 3000 下几何边界 1750：tick1749 PoseOnly；tick1750 不复用旧证书、A08 立即重核、发布坐标；（独立夹具）无中间采样的 tick1760 跨帧样本同样先重核后发布 |
| 拒绝与不可证明 | 短计划 50 到期紧跟撤销旧计划；无计划 Unproven 且不调用 A09；InstantaneousOnly 调 A09 得 Unproven 后保守重核；准备 fails；未登记 NotRegistered；待提交 Conflict 且不发布；非法样本/旋转/形状/计划/负数全部 InvalidInput 且不改发布值与证书 |
| 世界区域与既有预约 | 区域 100/200/300 时签发 expire=100、tick100 重核重签 expire=200 且均 <=A08 既有预约；区域放宽 None 且 A08 既有预约 due=1000 时 tick100 签发 expire=1000/Eff=900，不被错误放宽到 1100 |
| A03 已前进 A08 暂旧 | 窗口内 3 次样本后 A03=4.6/pv4，A08 仍 4.0/pv1；随后强移/转向/变形/新运动/失效/偏离/早停全部以当前 A03 4.6 或新输入交 A08 重核：A08 Pose.Position=4.6、pv=5(或4)、Plan=null、预约 DueTick=now、紧致 FatBounds（强移 [8.5,9.5]、转向 [4.1,5.1]、变形 [3.6,5.6]、失效 [4.1,5.1]、偏离 [7.5,8.5]、早停 [4.1,5.1]），Expansion 不因旧计划增加 |
| 499/79 保守边界 | 近整数刚快速度 2000000000/1999999999 与 0.8m 窄盒左入洞：真实 A09 手算 499/79，A10 证书 Expire/Eff 精确 499/79；499/79 前一刻仅姿态、到期 tick 重核且不持旧证过早；下一 tick 越界重建并清计划 |
| 同槽旧代 | gen1 发证后 A03/A08 移除；gen1 样本 InvalidHandle 且不写；gen2 同槽新代另发证；gen1 Issue NotRegistered、样本/强移 InvalidHandle 均不撤销 gen2 证书/不改 gen2 发布值 |
| 拒绝不提前发布 | 有证时 A08 移除，强移 RecheckRejected/PosePublished=false/发布值不变/证书已撤/RejectedSampleCount=1；待提交样本 Conflict 不写且 Abort 后保持旧快照 |
| 外部预测同刻有效/错时 | 外部真实 A09 预测 NowTick=0 同刻签发 Issued、BoundaryPredictionCount=0、后续窗口样本仍 PoseOnly 且预测计数 0；领先 NowTick=5/落后 NowTick=0 均 ClockMismatch 且无证，后续同刻样本立即 A08 重核（RecheckCount 增、预约 Due=当前 tick、清计划）；Unproven 携带伪造未来 NextCheck=500 返回 Unproven，tick10 立即重核并发布，不等500 |
| 已有证书再错时 | 先外部有效签发，再以预测 NowTick=5/权威 nowTick=3 调用 → ClockMismatch，同时旧证书被清（TryGetCertificate=false、CertificateCount=0）；随后普通样本立即重核而非 PoseOnly |
| 宿主前提 vs 产品缺陷 | 同刻但旧运动版本预测（Sweep 来自旧 +2，当前计划改 +1/rev2）：在计划/预约边界内产品接受（记录 Issued|当前planRev2|旧Sweep6.5）——因 BoundaryResult 无来源元数据，A23 调用方必须保证同源当前预测，属宿主前提非产品缺陷；一旦旧预测 NextCheck 超出新计划/预约边界或 Failure!=None/Horizon 不一致，产品在力所能及范围拒绝为 Unproven，证明不是空白信任 |
| 可撤故障注入（仅测试外壳） | 13 个故障逐项命中下表红项，均 exit 3 |

## 负控（注入层均标注在测试外壳 Subject/夹具，不修改产品）

| 故障名 | 注入层与可撤动作 | 必须命中的红项 |
| --- | --- | --- |
| window-backend-mutates | Subject.ApplyOrdinarySample 在真实 PoseOnly 成功后误调 A08.InvalidateMotion | window.first.noChecks |
| window-drop-publish | Subject.ApplyOrdinarySample 跳过真实调用，伪造 PoseOnly 成功返回但不写 A03 | window.first.authoritative |
| boundary-pose-only | Subject.ApplyOrdinarySample 在到期 tick 直接写 A03 并伪报 PoseOnly/旧证 | boundary.atExpiry |
| attribute-sync-breaks | Subject.NotifyOrdinaryAttributeSync 把 Retained 误报为 RecheckRequired | attribute.retained |
| actual-before-invalidate | Subject.ApplyForcedDisplacement/ApplyOrdinarySample 预先以旧计划调用 A08.ApplyActual（模拟旧实现顺序） | forced.noOldPlanExpansion |
| stale-a08-pose-used | Subject.ApplyOrientationChange 成功后用旧 A08 快照位姿回写 A08（模拟接线误用暂旧位姿） | staleA08.orientation.usesAuthoritative |
| reject-but-publish | Subject.ApplyForcedDisplacement 在真实 RecheckRejected 后仍写 A03 并伪报 PosePublished | reject.noPosePublished |
| old-gen-writes-new | Subject.ApplyOrdinarySample 将 gen1 句柄改写为同槽 gen2 后调用真实产品 | oldGen.noEffectOnNew |
| extend-cert-expiry | Subject.IssueCertificate 返回把真实证书 ExpiresTick +100 的结果 | window.certificate |
| allow-unproven | Subject.IssueCertificate 把 Unproven 伪造成 Issued 假证书 | unprovable.instantaneous.issue |
| accept-clock-mismatch | Subject.IssueCertificate 外部重载遇错时不报 ClockMismatch，改调内部签发绕过校验 | external.leading.rejected |
| accept-unproven-future | Subject.IssueCertificate 外部重载对 Unproven 忽略结果，改调内部签发 | external.unproven.future.status |
| keep-old-cert-on-mismatch | Subject.IssueCertificate 外部重载遇错时不调用真实方法（不清理已有证书） | external.existingWrong.cleared |

## 执行

- `dotnet run --project Experiments/AOI/WorldSpatialV1/tests/Independent/A10/Independent.csproj -c Release`
- `python3 Experiments/AOI/WorldSpatialV1/tests/Independent/A10/run.py` 依次运行 none + 13 故障，生成脱敏 `evidence/*.stdout.jsonl`、`*.stderr.txt`、`receipt.json`。
- 非目标：A12定时轮接线、A23/A21正式装配、观察者事件、Unity、并发/性能。
