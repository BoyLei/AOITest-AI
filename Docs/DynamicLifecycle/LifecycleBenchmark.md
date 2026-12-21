# 随机死亡与重生压力基准｜狗子

## 入口与对照条件
现有 AOITest 编辑器的菜单 **AOITest / Run lifecycle benchmark**；退出 PlayMode 后执行。也可创建当前项目 `Artifacts/LifecycleAoiBenchmark-20261221/RunRequested.txt`，15分钟内由已打开的同一 Editor 消费。不另开编辑器、不切场景、不保存场景，不与生命周期回归同时运行。结果目录内 `Status.txt` 的本轮 run_id、groups=36/36 和 PASS 必须与 CSV 一致。先检查强子独立生命周期回归结果；不要仅凭旧 PASS 判定新运行。

测试调用链：Unity Editor update → AoiLifecycleBenchmark.Run → EntityLifecycle.Advance / EntityMotion.Advance → IActiveAoiCandidate.Update / Query → Candidate marks → CapsuleLeases.MoveDynamic / SelectedAoi.ZoneAt → 独立逐 ID 真值检查 → CSV / Summary。对真实索引、实体生命周期和逻辑租约进行对照；不驱动表现后端、不做 GameObject、GPU、Frustum 实机计时。

固定条件：
- 200×200，间距1.5，17,689固定槽，实体身份重生后变更；逻辑死亡立即不参与候选，随机重生间隔0.5–2秒。
- seed=20261221，dt=1/30，死亡危险率0.20/秒/活实体，运动：0%、10%、100%，共享实体生成、随机事件和观察者轨迹。
- 六算法 Linear / Fixed Grid / Horizon / Mirror / NetOctree / UnityOctree。Horizon 为 adapter；Mirror 原库无逐项删除，适配器如何更新以实际源码为准。
- 30热身、120计量帧；2模式×3运动比例×6算法=36组，理想4,320计量行及5,400含热身 oracle。每组重新初始化。
- batch 每 tick 单次 Update（混合死/生/运动），staged 先发布删除快照，再发布重生快照，再更新运动。只发生对应事件时调用，运动0%时略运动阶段。staged 分阶段诊断不是生产单次批更新的拆账：额外调用会增加扫描成本。
- 每次更新使用两组独立复用快照，下一次提交前不改已发布快照。前一组全量事件明细被保存，并以每 tick event_hash 对比其他35组（包括热身）；死亡/重生计数逐 tick 和真实 EntityLifecycle 计数相符才通过。
- 候选：逐ID比较 `alive && Bounds.Intersects(query)`，重复/越界ID直接FAIL；分类/租约：独立圆形距离判定，实际 lease slot 是否存在、是否重复、alive数和合计全部验证。该夹具不创建 GameObject，不证明 GPU 或真实画面；独立回归另验表现和陈旧实体身份。
- Core CPU = index_total + query + mark + classify，生命/运动/lease 另列，oracle 和 CSV 在计时外。GC 线程计数只在4KB探针通过时采纳，覆盖 index/快照准备、motion、查询、分类及 lease；不含生命推进、oracle、报告格式化，也不是全帧GC。若不可用则 NA。
- 旧 MovingAoiBenchmark-20261221 工程及历史数据不覆盖。本轮是无表现的 Editor harness，样本数和计时范围与旧基准不同，不能直接相减声称死亡开销。后续需同一 harness、死亡率0、相同运动比例和算法再跑 batch control 才可量化死亡事件的边际代价。

## 输出
- Samples.csv：原始每 tick 测量、seed关联 run_id、mode、movers%、算法、tick、event hash、oracle状态、活/死亡/重生/event数、候选、三态、lease和GC。
- Events.csv：同一固定序列各事件的 tick、slot、death/respawn、旧/新身份；保存热身和计量。
- Summary.txt：每算法每模式每运动比例平均/P50/P95/P99/max/min、top5/bottom5（含对应 tick）、有效和拒收样本数。
- Status.txt：写 RUNNING、一组完成更新进度、全部成功才 PASS；异常/中断 FAIL，不将任何残缺 CSV 当通过。
- Compile/：直接使用本工程 Unity 2022.3.62f3c1 Bee 引用的独立 Roslyn C#9编译输出，不是实际 Editor 运行产物。

## 当前验证（2026-12-21 23:03）
新文件范围化 style gate 2/2 0违规，最新完整 Runtime/Editor 分程序集 Roslyn 编译均退出0且0条警告/错误。全项目门禁剩3既有格式问题（不在本次benchmark自有文件范围）。强子回归触发文件于23:02写入，原有 AOITest 进程仍存在但没有消费请求；Editor日志最后时间22:30、原Assembly-CSharp 17:38。Computer Use只能选中Stars-X窗口，Dock定位超时；没有打开新Unity编辑器、结束进程或声称运行通过。
**本轮真实性能及正确性结果待已有 AOITest Editor 恢复；没有任何新的 raw 样本，不提供性能排名。**
