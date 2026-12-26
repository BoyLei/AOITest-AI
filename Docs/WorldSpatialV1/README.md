# AOI 空间架构 v1.0：设计备份

[顶层设计、架构图与读写流程](architecture.md) · [原图（自含 HTML）](figures/architecture.html) · [外部接入接口（七项）](design/A.md)

本快照以 `research/aoi-004-history-r9` 的提交 `05fcfb6b8efe550019bab4a40def53e34424c1cd` 为父，保留其完整代码树；本次只增加设计文件，不宣称新架构已经实现、测试或提速。第 27/28 项的逐实体预约、通用 Deadline 与 FishMMO 首选后端的 AOI 正式接线属于本版本计划范围。独立实施 Plan、验收用例及相应评审在单独提交中冻结，不得以本设计代替验收。

## 正文目录

- [01 静态实体混合索引与占格存储](design/01.md)
- [02 动态实体连续数组与尾部交换](design/02.md)
- [03 稳定实体 Handle 与生命周期校验](design/03.md)
- [04 动态 AOI 冷热数据分离](design/04.md)
- [05 动静碰撞几何与 B 按需构建](design/05.md)
- [06 实际坐标写入与空间更新分离](design/06.md)
- [07 固定网格增量登记与 G 差集](design/07.md)
- [08 动态多层空间索引](design/08.md)
- [09 抗抖盒 A 与 B/G 边界](design/09.md)
- [10 G 缓存、有界 A 扩展和跨格续期](design/10.md)
- [12 多格实体覆盖计数与去重](design/12.md)
- [13 临时预测扫掠盒 P 与可配置预测期限](design/13.md)
- [15 转向后保留旧 A 并沿新方向扩展](design/15.md)
- [16 安全时间免空间判断](design/16.md)
- [17 最早边界时间与预约](design/17.md)
- [18 观察者独立状态与关注格查询](design/18.md)
- [19 观察者关注格差集](design/19.md)
- [20 格成员差量通知](design/20.md)
- [22 取消全场 BodyDirty 与局部精判变化](design/22.md)
- [23 完整格粗判与边界按需精判](design/23.md)
- [26 连续轨迹与统一测试驱动](design/26.md)
- [28 通用时间轮接口与可替换提供方](design/28.md)
- [29 热路径缓冲区预分配与复用](design/29.md)
- [31 完整事务提交与对外净变化发布](design/31.md)

## 33 项编号与合并关系

24 篇独立编号分册以外：11 → [07](design/07.md)；14 → [10](design/10.md)；21 → [12](design/12.md) / [20](design/20.md)；24 → [23](design/23.md) §4；25 → [顶层](architecture.md) §6；27 → [17](design/17.md)；30 → [12](design/12.md) / [20](design/20.md) / [31](design/31.md)；32 为 [22](design/22.md) 的历史诊断；33 仅可选 Burst/Jobs 对照，不是默认依赖。附录 A 不占 33 项编号。

GitHub 可直接阅读 Markdown 内的示意图、伪代码、格子图与表格；原始架构图的 HTML/CSS 另附，下载后离线打开即可。本备份仅提供项目内容；工作区中的历史研究报告链接仅保留标题。
