# 强子：跨帧双层观察者增量独立验收

时间：2026-12-22 00:34+08，云端 Linux .NET 10.0.100、C#9（目标语法版本），未启动 Unity、未改 Mac。产品核心 `../AoiObserverHistoryCloud-20261222/Assets/AOITest/Core/AoiObserverHistory.cs` SHA256 0b413e6927a6f7e9154f7626e8b4f516b9c8a22420ac59efdd55b8a9fe79e180，独立 `Program.cs` SHA256 0a6b0cd8a57efb0d3d6dccc7877d3d03931b8128c04e687614f5f6f997259998。CSharpGate 测试文件1/1 零违规。

## 实际执行结果

`TransactionTest.txt`：PASS assertions=1472576 observerFrames=4022 scans=73152 memberVisits=9872 exactTests=3119。4个固定seed（72943、41081、1729、9863），每500帧、两个独立观察者，加22个专项 observer frame；总数为断言次数不是测试项目数。三个工作计数为全部观察者全部帧累积，实际桶回调/列表成员/精确回调分别计数，再核对产品metrics，不把回调内全量真值计算或测试分配算进产品耗时。

## 独立真值与覆盖

- 维护测试自己的权威Body实体字典，包括同slot不同generation，独立细/粗格成员数组及Large合成位置。每帧从完整实体真值重扫，对所有活和上一帧存在的key计算Inside/Outer引用次数、Inside优先、可见性。用上一帧预期比较净迁移，不读产品历史数据作为真值。桶委托只返回当前索引模拟快照。
- 同帧旧/新桶进入、离开与保留格成员增删组合；重复格输入去重；同帧反向操作抵消；跨两个可见格仍Inside不输出hide/show；多格Boss ref次数、细→粗→Large保持身份，Large虚拟每band最多1。
- 两观察者不同区域和模式，分别消费同一不可变frame；每次B消费后核对A，A退出不清除B；远处实体更新对A零桶扫描/成员/精判/touched。静止空delta帧同样零工作计数。
- 相机同格Yaw变化与仅BodyDirty变化分别改变合成精判；粗模式0精判，精确切换/相机变化/重建须测完当前Inside，保持相机时仅实际Dirty或新Inside；候选按身份不重复。扫描上限为各band进入/离开格数量，保留格不整桶重读。
- same slot死亡重生旧key状态归零，新key单独迁移；跳过frame重建当前全量；旧frame拒绝；已Seal日志不允许写入；注入精判异常，旧version/zone/ref/visible保留，同frame重试成功。

## 边界

核心没有 Unity Camera、真实索引journal adapter、真实资源租约/预取或显示后端。合成精确谓词刻意独立于产品算法，仅验证何时对谁判定及输出状态，不是实际视锥几何正确性。旧代网络事件的入口拒绝由真实空间索引 generation fence 负责，本测试验证同slot身份交接，不验证实际迟到事件接入。多观察者退出测试为各自zone/ref结果清理，不表示已验证资源实例释放。Large便宜缓存由上层适配；本核心只验证输入虚拟命中差分，未证明真实世界Large零扫描。静帧计数0亦不等价于CPU/GC绝对为0。端到端真实Unity和性能测试待Mac恢复。

## 004冻结四源追加验收（2026-12-22 00:40+08）

运行前后四源SHA完全相同：
- AoiGridObserver.cs 825ed83a6cdf3388cfcea920b99e35ca32965a50d862e8356ada0895c365267d
- AoiObserverHistory.cs 74e100f1c4e57907451ec90adc04c6c56670e9b8b6e23036d921864cff4e0d90
- IncrementalLooseGridCandidate.Observer.cs 8b8e3e0fa10f554322cc96506c92e4197cd76c3cb5cf722f0e9ea8ef2d57bc4f
- IncrementalLooseGridCandidate.cs aac6ea2c0ecc967788f5496d1e51df8b26160e16c4ea49f6dac1638993e84bfc

真实冻结核心重跑 `CoreLatest.txt`：1,472,576断言、4,022 observer frames PASS，与初版一致。

真实冻结grid adapter测试 `RealGridTest.txt`：**PASS 788,674断言，1,211 adapterFrames，30 fallbackFrames，26,447 bucketScans，13,680 LargeScans，4,032 LargeDirtyTests，11,284 exactTests**。3seed×200帧×2observer+11专项。测试 `RealGrid/GridOracle.cs` SHA e53c8e9d7e7b493242926c7fb07efc901e80e0ce931ffa2a4537d6b787f0a00d、CSharpGate0违规。使用生产4源及最小托管几何/接口替身 `RealGrid/GridStubs.cs`；独立维护权威Body、上次Fat、层升降阈值模型，用区间交叉数量直接计算ref并同时和旧QueryBucketMembers对照；精判使用独立当前Body与合成视域Bounds相交，不是Unity六平面。

专项补充：真实多Flush同帧fine→Large→fine累计journal净变化0且始终有可见资格，旧代入口Fence拒绝、same slot换代旧态归零，真实观察者退出另一不影响；遥远observer静止且无delta时Large全扫/LargeDirty/桶扫描/精判均0，巨大查询30回退；旧frame拒绝；Stop/Build后旧session拒绝、fresh observer恢复；非法准备异常保留旧发布状态、同帧retry通过；Stop后原精确Query仍可调用。

历史首FAIL `RealGridFirstHarnessFailure.txt` 保留：从第19帧巨大范围恢复至第20帧普通范围时测试漏标cameraChanged；修正调用者视域改变flag，不改独立数学真值或生产代码。

范围：004仅真实网格+增量观察者适配托管验证，真实 Unity、主场景相机逐帧连接、渲染可见与资源租约层均尚不在此验收。Large工作计数累计，不是CPU时间；fallback30不可混称为正常增量。
