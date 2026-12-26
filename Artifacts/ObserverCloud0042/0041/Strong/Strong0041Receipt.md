# 强子 004.1 云端独立验收

冻结四源Hash前后完全一致：
- AoiGridObserver.cs fa7094137594d4949b2dfd55cd767e7362422cf7ed26f2a6dd8fdcf63413a720
- AoiObserverHistory.cs 652948850451f0903da5cc1226c5204e4530bc709cab358c18d73a4fa476fad8
- IncrementalLooseGridCandidate.Observer.cs 8b3ae3d449eb3d1ad06d4c808dec166ef0a01c2bda229fc0d17f0a61d76413a0
- IncrementalLooseGridCandidate.cs aac6ea2c0ecc967788f5496d1e51df8b26160e16c4ea49f6dac1638993e84bfc

云端 Linux C#9/.NET10实际运行；不改004原文件或Mac、不启动Unity。原004完整测试重跑统计逐数相等：
- CoreReplay.txt PASS assertions=1472576 observerFrames=4022 scans=73152 memberVisits=9872 exactTests=3119
- GridReplay.txt PASS assertions=788674 adapterFrames=1211 fallbackFrames=30 bucketScans=26447 LargeScans=13680 LargeDirtyTests=4032 exactTests=11284

专项追加后 GridFinal.txt PASS assertions=788767 adapterFrames=1220 fallbackFrames=30 bucketScans=26753 LargeScans=13688 LargeDirtyTests=4036 exactTests=11289。GridOracle.cs SHA 4d9e1755f76b62018432f30f08aa21ba94a0f74b685f9e822df4eb5cd2b11257。StyleGate.txt：测试源1/1零违规。

新专项：
1. 同一封存池化版本给两观察者，状态独立；下一Begin后旧frame IsValid=false；不只adapter，fresh AoiObserverHistory直接Advance旧frame也必须拒绝。
2. captureDeltas=false：多Flush移动、跨层及删除真实对象，HasCompleteDeltas=false，两个观察者全量重建并Large全扫，同时仍等独立真实Body/Fat/层量化oracle，旧死亡身份清零。
3. captureDeltas=true恢复：不必要全量重建不得继续；下一静止帧0桶/精判/Large全扫。
4. 一个观察者错过一帧，另一个正常消费。池化旧版拒读；遗漏者仅自己重建，新的generation状态正确；Stop使最后frame失效。
5. 独立public Journal各自拥有storage，后续另一个journal不能污染前一封存实例。

重跑继承004的全部随机、真实索引、事件和错误恢复场景。注意Frame内部CellDelta/BodyDirty等未逐getter检查有效性，当前内部调用从guard入口进入；后续内部模块不得单独长期缓存这些集合。外部对已失效frame使用Advance已实际拒绝。

**边界**：纯核心及真实网格适配器在托管几何替身上实际执行，不是真Unity Camera、渲染、资源租约、主场景集成；计数是回调/实际工作量，不是CPU或GC性能结论。等待004.1公平性能和Mac实际Unity验收。
