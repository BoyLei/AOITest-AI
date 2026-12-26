# 新 AOI 实施预检｜基线、可复用代码与并行边界

**实施前只读清点，不是活动 Plan、实现或放行记录。** 本说明只回答从哪里切、谁写哪些目录；需求方的条目映射、独立测试方的用例和批准后的 Plan 仍是正式入口。未改项目文件、未新建分支、未提交或跑产品/性能。 [顶层设计与各分册](../architecture.md)。

**工作基线**：[研究提交 `05fcfb6b8efe550019bab4a40def53e34424c1cd`](https://github.com/BoyLei/AOITest-AI/commit/05fcfb6b8efe550019bab4a40def53e34424c1cd)，分支 `research/aoi-004-history-r9`，根树 `60779468950c6e83fb0b15b78859be41d4dfff22`；共有 1,533 个树条目，清单未截断。直接父 `e0d25c7ea73f53e53e58774fd3ab72ced20bf8f1` 是 M1。正式 `main@163ecd2af37ba912abfd963e9f68dcabf8b9050e` 是 004.2 八路线，不含本轮实验。云 Linux 只读确认已有 .NET 10.0.100。实施时需从上述固定提交取得完整隔离工作树，新版本不以旧压缩包冒充 Git 基线。

### 最小切入点与可复用资产

| 完成次序 | 独占目录（拟） | 要复用的行为、不能照搬的假设 |
|---|---|---|
| 0：只先冻结公共契约 | Contracts/，单一作者 | 世界/会话归属与 Slot+Generation 分别校验，明确格和区带语义、已发布版本和缺口、NotFound vs Hidden。空间判定不能依赖 Unity、200ms、时间轮或主相机。[现有身份键](https://github.com/BoyLei/AOITest-AI/blob/05fcfb6b8efe550019bab4a40def53e34424c1cd/Assets/AOITest/Core/AoiObserverHistory.cs#L28-L46)不携带世界所有权，仅比较这两个字段还不够。 |
| 1A：动态身份和紧凑记录（03→02/04） | Storage/ | [旧尾部交换](https://github.com/BoyLei/AOITest-AI/blob/05fcfb6b8efe550019bab4a40def53e34424c1cd/Assets/AOITest/Core/IncrementalLooseGridCandidate.cs#L464-L473)可移植行为，但实体引用列表不是连续热数据；新行只持稳定句柄与 AOI 数据，不复制业务位置，移动映射不产生格变化。 |
| 1B：G 净差与静态实际占格（07/11 与 01） | Membership/；Static/ 另席 | 承认分层、多格、负格、不规则孔洞和任意输入顺序；以集合相等及精确成员差决定桶写。参考[旧 Reindex/AddCell/RemoveCell](https://github.com/BoyLei/AOITest-AI/blob/05fcfb6b8efe550019bab4a40def53e34424c1cd/Assets/AOITest/Core/IncrementalLooseGridCandidate.cs#L325-L425)，不能把其矩形、动态 Large 或完整块证明当静态烘焙事实。此处不做场景烘焙器或引擎流送。 |
| 2：单写发布与观察者净状态（06/12/18–22） | Publication/、Observers/，各一席 | [已有 Seal/快照失效](https://github.com/BoyLei/AOITest-AI/blob/05fcfb6b8efe550019bab4a40def53e34424c1cd/Assets/AOITest/Core/IncrementalLooseGridCandidate.Observer.cs#L20-L105)、[变动记录](https://github.com/BoyLei/AOITest-AI/blob/05fcfb6b8efe550019bab4a40def53e34424c1cd/Assets/AOITest/Core/AoiObserverHistory.cs#L111-L231)可作对照。旧类使用具体索引帧和可选全场 BodyDirty；新粗 AOI 为观察者各自订阅、逐格差量、同批净转换；版本断裂局部重建。二者不应直接继承共用实现在同一 partial 类。 |
| 3：可替换预测后端和表现裁剪 | DynamicBackend/ 与 Precision/ | [预测矩形证书](https://github.com/BoyLei/AOITest-AI/blob/05fcfb6b8efe550019bab4a40def53e34424c1cd/Experiments/AOI/T200-L1/Product/work/Prediction/IncrementalLooseGridCandidate.PresentationGeometry.cs#L13-L36)及[按需测真 B 的证据](https://github.com/BoyLei/AOITest-AI/blob/05fcfb6b8efe550019bab4a40def53e34424c1cd/Experiments/AOI/T200-L1/Product/)只在前置条件下复用。动态矩形的等面积证书不可推广给存在孔洞的静态占格；旧 TryClassify 给的是矩形视域精判，不等于粗区带。调度可对照[DeadlineContract](https://github.com/BoyLei/AOITest-AI/blob/05fcfb6b8efe550019bab4a40def53e34424c1cd/Experiments/AOI/GenericDeadlines-M1/Runtime/DeadlineContract.cs)；此处为较早的预检意见：不接 M2/M3 的旧范围已被第 28 章与 C2 替代，本轮实际 AOI 接线必做。 |

### 如何让并行实现互不覆盖

建议在 `Experiments/AOI/WorldSpatialV1/` 新建隔离原型（基线无同名目录，不参与正式 Unity 自动编译）。契约/工程清单只交集成者写；契约冻结成一个提交后，以该提交创建每模块一个分支及独立工作树。1A 与 1B 能同时写自己的目录；静态与动态只共享冻结的 CellKey/Handle 契约，不写共同桶字典或文件。独立测试位于测试方独占目录/分支，实施者自测另放在所属模块下，不能改独测来解红。接入适配器、项目文件、汇总、默认开关与提交审批均不分散给多个实施者。

每席开工前比对共同父提交、工作树干净状态与路径允许清单；集成者先核变更路径和接口未漂移，再按依赖合并到独立集成分支。需改契约，先暂停所有依赖席、形成新契约再复审；不得回写冻结参考的 `Assets/AOITest/Core`、`T200-L1/Product`、历史 JSON/CSV 或动正式默认。核心可先用抽象的只读姿态和无表现消费者测，不要求 Unity 或旧大工程能在云端运行。既有 L1 功能/性能仅作对照，不是新架构验收。

**门槛**：等待主控放行同版模块 Plan，明确本期模块、契约版次、实施与独测对应关系以及隔离输出路径。尚未冻结的 Large 阈值、动态/静态实现阈值等不应藏入公共 API 或冒充已确认需求。
