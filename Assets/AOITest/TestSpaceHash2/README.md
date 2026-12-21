# SpaceHash2 | 原始学习源码已下载，尚未接入下拉
- 固定版本 [37ed62d9d829bd6bd038bbae7be6f614783560b4](https://github.com/UnioGame/spacehash/tree/37ed62d9d829bd6bd038bbae7be6f614783560b4)。源码及两种语言的 MIT-ZARYA 许可证已完整保存在 `Reference/TestSpaceHash2/Upstream`，位于 Unity Assets 之外，避免自动编译。仅用于学习研究。
- 原版 MIT-ZARYA 要求保留许可证；如果衍生软件提供多语言本地化，俄语本地化也须完整提供。当前仅保存源代码，不改动原库或接入产品。
- Linux .NET 8.0.428 原源码合成测试 52/52；不是 Unity 运行或性能证据。原始 C# 文件的 Git blob hash 与固定提交的 GitHub 内容完全一致。
- 数据结构是有界二维规则网格：坐标取格索引，将点和 ID 加入对应格；半径/环形查询只搜索相关格，按距离筛选；Get 会排序命中。越界坐标归入边缘格。支持重用结果列表；原 API 有 Add/Clear，无独立 Remove/Update，移动数据需在调用层重建快照或设计增量适配。环查询不是按上次状态防抖。
- 暂不注册下拉：原 API 是点查询，而本轮共享基准使用 Bounds 候选矩形与逐帧真值。后续适配需验证保守覆盖、去重、移动、边界以及六库同参数实测。不能直接沿用已有排名。
