# Incremental Loose XZ Grid (fine/coarse)
目标：直接接收逻辑坐标/尺寸/生命周期事件而非逐帧全图遍历；松散 FatBounds 稳定索引，精确真实 Bounds 判定；多层大小适配且唯一层登记。
最短正常链：EntityData 生存期/位置状态变更 → QueueUpsert 或 QueueRemove(slot,generation) → FlushDirty → 查询两层粗候选＋大对象 → stamp去重＋真实AABB精筛。同步主线程，不使用无约束外部异步发送。
- slot 稳定数组索引；generation 由权威实体生存期提供，正 long。同代更新按事件调用顺序覆盖；墓碑阻止同代晚到上报；新代替换。
- Pending 中同 slot 保留最后一条合法事件；Flush 一次批处理。静止不扫描。直接事件实现独立测试；全快照 API 兼容但会扫全长并单独计数。
- Entry 保存一份真实 Bounds、FatBounds、代次；桶引用 Entry，Entry 反查 cell→bucket slot，swapback O(1) 搬动。仅在实际包围盒越出 fat 时重算层和格；同层重叠区不重新登记。索引中 fat 的滞回是性能策略，不改 AOI 显隐状态/视野滞回。
- 细8m、粗32m、fat X/Y/Z 余量1m；细覆盖 >16 格升粗，粗想降细需 <=8；粗覆盖 >64 升大对象集合，大对象降粗需 <=32。极端有限坐标超 int 格坐标或 AABB 过大走独立大对象集合，不重复登记。过大的查询可回退活动实体精判。
- 验收：同种子同查询，负坐标、巨型/跨格/Boss、远距移动/瞬移、旧代/同槽反复出生死亡、尺寸改变、重复事件、同代墓碑、fat 内移动零索引增删、跨层/降级防抖、两层查询无重复且精确 oracle、静止直接事件帧不扫。公平性能计入 Queue 和 Flush、区分全快照备用路径。
边界：在 /tmp 隔离开发，当前运行项目不改、不另启Unity，待阿飞允许集成。

补充用户确认：以世界(0,0)为固定网格原点，不随玩家/观察者移动，负坐标 floor；粗格宽度固定为细格4倍。fineCell 可配置，默认8m仅初值，4/8/16m独立敏感性测试。各层注册最多一次，同层可多个桶。尺寸变更属于同Handle dirty；仍被旧fat完整包含时通常保持索引。仅真实缩小且重新计算fat后达到更低层降级阈值，允许一次repack降层；普通同层缩小零索引改动。升级与降级不同阈值，避免边界尺寸震荡。generation long 由调用方提供，必须在同一槽位生命周期间严格递增、不能回绕；快照兼容器使用 checked 自增。
快照备用 API 无 generation 参数：只能识别跨帧 alive 位变化，不能识别同批 alive→alive 的换代；真实事件接口才有此契约。快照预检活Bounds后才修改索引，非法输入拒绝且不遗留半批。LastSnapshotScanned 是该次快照逻辑槽数，不表示实际循环次数；预检与差分的全量遍历开销均计入快照 Update，绝非直接事件性能。

集成草稿：Integration/Assets/AOITest/Core 七文件，仅隔离目录。EntityCatalog.Checked TrySetPosition/TrySetSize、TryDespawn/Respawn 同步Changed；SelectedAoi仅新候选订阅，初始按真实EntityId批量登记；老候选维持快照。新EntityMotion.AdvanceIncremental仅遍历预选移动者，现有生命周期模拟仍可能扫描全体（与索引计时分隔）。AoiDemo用事件队列及Flush，Queue成本包含motionMs，Flush成本入IndexUpdateMs；视觉租约和旧模拟不是完全增量，还需独立优化/评估。恢复原MovingBenchmark后仍用直接事件。老AoiRegistry.Create和SelectedAoi三参构造保留六候选，AoiDemo新增五参调用包括第七。Inspector细格大小1–32m，改变明确重置演示世界；旧场景保留字段默认值。真实Bounds尺寸变化支持索引，但当前胶囊渲染高度由Config全局决定，任意Boss显示还需独立视觉验证；本轮重点索引正确性及性能。
集成复审修订：已提交事件即使 motion/lifecycle 关闭也必须触发真实动态租约/查询/Publish。初选事件模式及观察者移动按实际位置动态租约；晚于演示 Update 的其他 Update 事件在 LateUpdate 发布前补 flush/re-evaluate；晚于本演示 LateUpdate 的变更留至下一次提交。世界重建/销毁主动解除 Changed。目录先验证新实际 Bounds 再写入/通知，避免无穷包围盒导致镜像分裂。旧 legacySmoke 保持六算法。只有XZ真实extents缩小才允许fat内按覆盖阈值降层，纯Y缩小不触发XZ重打包。
跨算法切换：目录 Revision 只在成功权威变化时递增。曾变更的整个世界一直使用真实坐标租约直到显式重建；旧候选如 Revision 未提交则按旧快照API同步（包括LateUpdate前的外部事件），不为静止无变更时扫描；进入事件模式重读所有权威Bounds并按实际EntityId登记。已有中心点AOI分类口径保持；新网格索引与视觉圆形区解耦。
