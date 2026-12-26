# 远处实体在动：本项目 Fixed XZ、Linear、R10 如何维护空间索引

**结论：三个实现的更新路径都没有“离观察者远就停止维护”这一条。** Fixed XZ 靠不改相同的桶，Linear 直接不建空间索引，R10 在已证明的窗口内省掉格子检查。三者节省的是不同的工作。只有对查询候选做筛选，不会使上游移动更新自动变便宜。

### Fixed XZ Grid：同格不写桶，但移动帧仍量化坐标

调用 `GridCandidate.Update` 时逐槽遍历。死亡且前后均死亡才先跳过；其余按真实 Bounds 的 X/Z 最小最大值算新旧覆盖，8次 `floor(坐标/8m)`。旧新覆盖相同且都存活，立即跳过桶操作。不同则保留交集，离开的格 `List.Remove(slot)`，进入的格 `Add(slot)`。出生加入所有所占格、死亡移除旧覆盖。远处和近处规则相同。若有其他实体在动，一个一直不动但仍存活的实体也会被这次 Update 检查。不是“算一个中心格”。[冻结源码：AoiRegistry.cs 176–290](https://github.com/BoyLei/AOITest-AI/blob/163ecd2af37ba912abfd963e9f68dcabf8b9050e/Assets/AOITest/Core/AoiRegistry.cs#L176-L290)

### Linear：没有格ID、跨格检查或重新登记

没有存活掩码时，`LinearCandidate.Update` 只验证输入并将 `items` 切换到本帧 Bounds 数组；有存活掩码时遍历掩码，比出死亡/重生，对密集 `activeSlots` 末项交换删除或追加。`Query` 才遍历每个活槽，用 `Bounds.Intersects(查询体积)` 精判；每多一个需要查询的观察者，扫描可能再发生一次。没有远处专用动态或静态清单。[冻结源码：AoiRegistry.cs 68–170](https://github.com/BoyLei/AOITest-AI/blob/163ecd2af37ba912abfd963e9f68dcabf8b9050e/Assets/AOITest/Core/AoiRegistry.cs#L68-L170)

**适配器不能忽略。** 以上两条在项目统一驱动里，只有 `Entities.Revision` 改变才执行全快照 Update；但一旦改变，会先把**所有槽的** Bounds 复制到双缓冲，再复制生存掩码。算法内部的 Linear 换引用不是端到端 O(1)。全静止、Revision 不变时跳过此更新；若只是镜头变化，仍可能 Query，并不触发移动索引 Update。[统一驱动 163–185、191–235](https://github.com/BoyLei/AOITest-AI/blob/163ecd2af37ba912abfd963e9f68dcabf8b9050e/Assets/AOITest/Core/AoiUnifiedAlgorithmBenchmark.cs#L163-L235)

### R10：移动样本仍要提交；有效安全期不做格几何

以下是冻结的 T200/r2 派生版本（产品清单 `04b941eb…82ff78`）的 `DirectionalDualBoundsCommittedTime200` 路径，不代表所有历史 R10 或线上默认。A 是已登记的缓冲盒；P 是接下来 200ms 已知直线运动的扫掠范围；G 是实际已登记的格成员。`CommitPresentation → IssuePresentation`：若 P 在 A 内，给足200ms；若 A∪P 可放进实际 G 的完整矩形，只扩 A 元数据、给足200ms；否则按实体运动前缘到格边的最早时间，保守地签较短前缀，不能证明则回退。Large层、无效计划、尺寸/身份/版本不再满足，不能照用原证明。四个角/单格/中心点不能替代完整覆盖。

```text
收到移动样本 → 校验绑定和时间，排入 presentationDirty
FlushPresentation → 验证计划仍有效；提交最新真实位置/实体包围盒
  未到 Due 且证明有效 → 返回，不比较 A/P、不量化格、不登记
  到 Due → B 仍在 A？是：沿用
             否：可在正式登记 G 内把 A 扩到实际 B？是：只改元数据
                 否：Reindex(真实 B 形成的 Fat Box)，同层更新桶差集
  必要时签发下一个有依据的安全窗口
```

`AdvancePresentationClock` 单独不会扫描所有实体，也不会替没人发样本的实体自动发布。移动样本一旦转入 `presentationDirty`，Flush 就需遍历；这不是时间轮已经接了 AOI。静止实体若驱动不发事件，无须该样本路径；若驱动照发，不可假定免费。查询端某个观察者“不看它”，不会撤掉该实体在世界索引中的样本工作。源码文件索引：`IncrementalLooseGridCandidate.Presentation.cs:89–108,158–222`；`.PresentationGeometry.cs:13–51,69–102`；`IncrementalLooseGridCandidate.cs:273–289,484–550`。[冻结源码包及原始数据](../README.md) · [普通帧使用计数与剖析](../README.md)

### 能迁移什么，怎样避免漏查

1. 若目的只是同格不重新登记，Fixed 和 R10 都已做到；不要再用“未改桶”代指“入口不花时间”。

2. 过去本地候选中没有实体，不代表它下一帧不可能进入。真要让远处动态实体少处理，可另提**保守远处粗覆盖**设计：索引粗范围覆盖下次唤醒前的可达区域，视域进入或镜头跳切时先从该覆盖发现它并补准，再交给读者。瞬移、速度/尺寸突变、跨多格大体型、死亡同槽重生需可靠失效；否则保留基线路径。这是待验证建议，不是上述三种的现有实现。

3. 工作量要分三套计数：源端实际发了多少移动样本；算法算了多少格/写了多少桶；查询读了多少候选。远处只减第三项时，不能算成减少移动索引维护。
**本次为源码审阅，未运行性能或修改代码。**
