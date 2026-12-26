# 粗格默认 / 精确视锥选项｜强子独立验收计划
2026-12-21 23:42 +08 / 尚未实现完成，不在正在运行的 AOITest 写入，不启动第二 Unity。

```mermaid
flowchart LR
 A[固定相机八角、距离带、事件与对象真实AABB] --> B[被测 QueryBucketMembers / CameraBucketInterest]
 A --> C[独立 closed floor 网格模型]
 C --> D[Inside 和 Preview集合 / Outside差集]
 D --> E[独立预取预算、实际租约历史]
 A --> F[独立 3D 六平面与对象 AABB]
 B --> G[实际粗格三态、租约、精确开关渲染集合]
 E --> H{逐帧集合和增减准确？}
 F --> H
 G --> H
```

## 约定（阿福与彪子已回复）
- 默认粗格：以真实相机有限视锥八角的 XZ 外接 AABB 对**实际登记的 FatBounds 对应细/粗格**求闭区间交集，而不是实体中心，也不是直接 Body.Intersects。Large采用虚拟粗格范围；超大查询退化必须保持同一粗格语义。粗格忽略 Y，故可能含本次不实际渲染对象。
- Inside：命中任何 Inside 登记格；Preview：未 Inside、命中加buffer的格；Outside：其余。三者互斥完整，不因精确开关改变。相机位置/角度/投影变化需更新八角XZ范围；只改变真实视锥而不改变网格范围时，粗集合不变，精确结果可不同。
- Preview按B预算只预取资源、不创建实体实例；Inside正常租；退出到Outside先隐藏、超时或预算压力释放。所有观察者状态独立（本轮如只实现单观察者，则不将多观察域写通过）。
- 精确开关默认false，仅对 InsideLoaded 的 actual Bounds 做真实3D视锥精判并控制render，不改变 Inside/Preview/Outside、租约以及预取；此精判不是遮挡判断。原六算法/既有 benchmark 不改模式口径。

## A. 独立粗格核心测试
采用同候选接口、新建独立测试源，不把现有 Query（精确AABB）当粗格oracle。固定 seed=72943，控制已知fatMargin、格径与阈值。独立计算每次登记的闭区间：min格 = floor((center - extent - margin)/cellSize)，max格同理；细层8、粗32是默认fixture参数，不依赖产品Range(). 每个layer里按矩形格交集判是否命中，Large按粗虚拟格；跨格同slot输出一次。若实现失效坐标或无穷值有明确策略，测试合法范围及非法拒绝。
1. 同格但实际AABB相距，粗Query命中、原精确Query不命中；同XZ格高Y远离，粗命中、精确不命中。验证不是偷偷精筛，也不扩大旧Query。
2. 负坐标、格线正好相切（闭区间）、细/粗实际覆盖、两格重叠只出一个slot、Huge fallback以及大查询fallback。Boss中心远离但身体跨查询：真实Bounds与粗登记两者均有候选；不能只按中心格。
3. Fat内移动/同层大小波动：登记范围不变且粗结果不变，旧精确结果随真实位置变化；越Fat增量跨格、宽大缩小跨阈降级及纯Y缩水不触发XZ降层；过期generation、同帧槽复用后不得返回旧登记。
4. 固定 seed 混合位置与大小，便于构造明确 fresh fat 输入；每个批次核对实际返回完整集合、重复、陈旧ID和近/远查询。不可用被测GetLayer或内部Member作为独立真值；若层级受滞回历史约束，独立账本记录上一fresh fat、层、阈值和generation作为预期。

## B. 真实Camera及观察域状态测试（需真正Unity）
1. 单个真实Camera，透视俯角40°、orthographic俯视、不同Yaw/FOV/Height/aspect、靠近水平视角但有限far；Near/Far八角投影至XZ（独立 Camera.ViewportToWorldPoint或投影矩阵反算），以有限AABB+buffer确定格范围，逐对象匹配层级检验三态。记录相机near/far和平面，避免地平线导致无限范围；不把frustum AABB当精确polygon。
2. 每帧先按上述格模型生成Inside、Preview、Outside全集；独立lease状态机记录进入、缓存、隐藏、外区时间及B预算，不调用被测Interest的状态判定。Preview不创建实例；Inside第一次进入租约一次，same identity保留slot；精确开关不改变三态、预取状态、rents/returns；Outside立即不可见、超时归还一次；未到超时回Inside复用旧lease。若没有公开budget/lease统计，先与作者对齐，不用计数猜测。
3. 在同一相机姿态对比 coarse 与 precise：遍历已Inside且已租对象，独立用 Camera投影或 GeometryUtility.CalculateFrustumPlanes + 手算 AABB 最大/最小投影（六平面内半空间）测试真实3D包含/相交；coarse预期就是InsideLoaded，precise预期 InsideLoaded∩真实frustum。放同格高Y、视锥斜边外但XZ AABB内、Boss中心外身体在frustum内、Near/Far边界对象、完全不可见后重新进入。要求precise集合是coarse子集，并有不少于一个被精筛移除及一个保留的实体，否则测试没有实际分辨力。
4. 固定相机位置做小幅Yaw/Pitch/局部旋转，让八角AABB量化后的格范围保持不变但实际视锥边缘越过探针，断言粗三态、租约、预取及候选变更次数不动，精确render可变化。再移动相机跨格，核对三态和租约差量。不限制帧率、不将场景全部GameObject创建。
5. 对同一frame的精确开关来回切换24次，验证默认false、开关仅影响渲染（GameObject renderer enabled，必要时 GPU/mesh另测，不能从内存状态外推像素）。死亡/重生、旧handle迟回、尺寸变化穿越边界。若已有可见的租约位置保持一致，外区不可被精确开关意外恢复。
6. 旧六算法/旧benchmark入口保留，对照历史算法序号和旧query语义。新模式成为第七显示策略后，不用新相机模式下的数据冒充旧固定圆形10/2/30基准。

## C. 证据及边界
- 核心候选可先用实际Unity托管数学DLL+.NET隔离跑；这不是Unity实机。真实Camera+GameObject表现需要已有Editor串行执行，等待阿飞协调；不打开第二实例。
- 输出按固定候选/设计版本SHA，列逐测试pass/fail、断言数量、query数、证据路径、场景、世界参数；性能另有统一benchmark，当前正确性测试不参与性能计时。
- 由阿贵/彪子最终接口和预算阈值确定后方能冻结实际测试，严格模式并非遮挡、预取仅模型时明确未实际加载Addressables、多Observer/移动端/IL2CPP仍分别待验。
