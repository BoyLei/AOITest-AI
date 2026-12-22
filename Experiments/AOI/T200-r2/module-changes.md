# 实现和复现
以 v3.2 独立复制（八源 783b0c0d…），保持默认 Early 与旧策略。新策略 DirectionalDualBoundsCommittedTime200，原对照 DirectionalDualBoundsGrowInPlace。新模块 Presentation.cs / PresentationGeometry.cs，既有 Entry、正式 Flush、R9 外部输入和观察会话各仅有接合点。
- 驱动必须在一帧真 B 已 Flush、未 Seal 时 TryCommitPresentationPlan(slot,gen,version,frame,B0,v,sourceEnd,out handle)。时间域60Hz，最大预测周期12帧；可预先承诺更长，但每个空间窗最多12帧。future truth 未被读取。
- QueuePresentationSample(handle, frame) 以受控表达式 B0.center+v*((frame-start)/60f) 求值；这是本帧真实表现样本，不是服务器包。改轨必须先取消旧计划；外部 QueueUpsert/Remove/权威段会撤销或提升待处理样本。旧50ms管线没有承诺句柄，继续原路。一般属性更新不调用本入口；本轮未改真实 Unity 移动控制器/技能网络接线。
- 单层完整矩形成员证先核当前表示范围、成员总数和每个真实键。包含孔洞/异常层/数值不可靠时保守降级。P 含在 A 内：不改盒、不动桶；U=Union(A,P) 的实际可表示闭 Bounds 在全部原格内：只扩 A、推进版本；U 出格：沿真正 B 前沿估算最早出 G 时刻，在原 float 几何上验证最后的合法整数帧和存得下的 U_prefix，签截至首次必须复查的帧。向负方向等号也先醒，实际处理仍按原量化及闭盒。
- 普通已签采样只核身份、会话、source、tick、到期、A/失效版本及事务，发布前再确认，没有 P/A/Range/成员几何。保持真实 B 更新、BodyDirty、观察者事务。到期以真实 B 和 A 判断，最多调用一次基于实际 MakeFat 的 Reindex；只有原提交路径仍有至少200ms可知未来才从最新真实 B 续约。无真实样本不推进身体、不复用旧计划。
- 只读窗口 TryReadPresentationWindow 给出完整预测扫掠、期初、首个必须检查的 DueFrame，和三分支。原接口 TryReadDualBounds(Fat,Body) 可读正式体与盒；旧 Green 在传统回退路径的诊断不同于已承诺路径的独立 P。T200 真路径额外物理比较统计见 TotalT200ActualChecks 及 TotalT200IssueContains；不能只看旧 P 的计数。
- 工作证据：冻结清单检查(cd Prediction;sha256sum -c ../Evidence/product.sha256)；在此目录 dotnet run -c Release --project PlanTests/Plan.csproj，历史 Checks/Builder、ActualTests/Actual、ExpandTests/Expand 同理。默认状态、正式硬件和性能提升都不得通过开发者小例子断言。

## 审查触发的两次修正
首冻 e4197c…：在旧源注册后接管新计划，旧裸样本/旧生产句柄仍然能发布。r1 f14298… 给双方加相同所有权：接管递增旧来源代数、收回旧段；显式新的合法源可取回发布权；同一事务合并只发最后合法 B。旧50ms无承诺源服务同前；能接收新计划的关闭臂不是历史 v3.2 二进制。
r1 另有负向真实 minX=0 仍属0格但外加 margin 提前添 -1 桶。r2 7e3740d2… 只改有效 T200 的到期接缝：先看能否在实际 G 内完整表示 U(A,当帧实际 B)，能则只写 A/版本和撤旧证明，不能才走原真实 Reindex。这项不使用未来位置、不改任何默认/对照/小步快路。TotalT200DueActualMetaGrowth 已计入 TotalT200MetaGrowth，不要重复求和。正向 maxX=8 确实使用新桶，与负侧等号不同。
