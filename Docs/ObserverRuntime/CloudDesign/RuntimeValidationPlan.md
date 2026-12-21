# 004.2 实际Unity验收计划
1. Mac只在云端测试通过后，核对当前AOITest HEAD与本包1fdfbe9基线，十C#源SHA、五新增meta唯一。保留003及既有SceneBounds/中文注释。实际Unity2022.3真实引用静态整编后，由唯一现有AOITest Editor串行Refresh和导入；不得关闭或重启正常Editor，也不要抢其他应用前台。
2. Inspector选第七算法，useObserverHistory 默认off，实际原003 path启动无journal。toggle true后下一Update开始，LateUpdate同帧最终Seal一次，禁止旧完整Evaluate参与，切回false使用真正003，CameraBucketInterest及CapsuleLeases实例不重置。再切true首帧重建，区域净变化符合真实状态，不因策略切换让同一个已可见实体闪烁/重租。如切算法或renderer，沿用原已有重建机制；世界重建与OnDisable/OnDestroy必须取消旧开放事务。
3. 实际相机同格Yaw/FOV变化，粗区域不重扫但精确资格随真实3D Bounds和6平面；静止无dirty时004历史整桶扫描0、精确无相机变化0；真实Body在Fat内变更仅精确更新（粗不扫），跨Fat、尺寸降/升层、瞬移、多格Boss、Large、巨视域回退核对独立全量真值。
4. 同一帧多个Flush、迟到Update死亡或换代和跨格事件；同slot重生旧代先退租、新生命按最终状态，Late只封存一次，取消旧身份引用，不能同帧中间hide/show。晚于本调度的其他LateUpdate事件按下一出版版本处理。多观察者独立适配器已有云测试，实际场景仅单主相机，不宣称新预览资源共享已实机完成。
5. 预算压力：严格实际Inside/Preview/Outside和Desired集合对照；超capacity同距离+slot排序，Preview不创建实例，create/prefetch budget任何策略都不超，Outside先隐藏按超时/压力回收。未超容量时合法创建顺序可能不同，验收最终集合、限额及延迟而非强求每个租约slot hash完全一致。三种表现后端与已验收003粗/精逻辑不变。
6. 使用相同seed/轨迹/活体情况/大小变化/观察角度，003和004.2分别运行，禁止同帧执行两套生产策略；计时覆盖真正Update+LateUpdate+上层租约/表现；记录CPU Mean/P95/P99/极值、GC/BucketScan/MemberVisits/ExactTests/区域净变化、索引注册与更新、预取和创建回收。不能将云端替身秒数当真实Unity性能。用户实际Inspector和截图确认后再提交。

7. settled静止且MeasureEvery关闭时，003生产本来也可跳过Eval。004需验证仍封空frame保持连续，但既无成员扫描也不重复Prewarm/MoveInterest/PublishWorld；记录两策略实际调用与跳过数，不能拿003强制每帧完整查询的云端优势当正常生产场景收益。
