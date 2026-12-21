# AOITest 四模块改造
Goal: 一个可切算法和渲染器、仅逐差分更新 50m 胶囊的独立 3D AOI 实验。
1. SelectedAoi：选择并缓存六个索引的 build；输出候选与 15/23m 或网格 AOI 分级。
2. AoiPresentation：消费 lease 和权威 zone，管理白/暗红/黑与轮廓；不存在自己的 AOI 判区。
3. CapsuleLeases：按 Z 行求 50m 圆覆盖的 X 区间，退出先归还、进入再租，稳定保留 slot；32 个持久 mesh 仅在对应模式初次启用生成，可选 GPU command buffer；GameObject 模式只按首次租到某 slot 惰性创建，不使用 Collider。
4. AoiSelector：算法菜单；渲染工具栏独立。任一真正切换完整重建当前 50m；同选项、不支持则保持不动。
验收：128 路径 × 4 万格独立逐格参考；Unity 正交测试保持以前报告独立，新的场景须在真实 Metal 中检查三个模式同帧颜色、退出隐藏、切换完整重建、普通移动只借还进入和离开的ID。只改 AOITest，不强设帧数。
