# Goal
验证 Inspector 全部数值与开关的实际生效、范围约束、输入保留及必要重建。
# Module
AOITest 独立演示：AoiDemo、AoiConfig、AoiPresentation、Inspector。
# Constraints
不改变 Project3D，不新建 Unity 工程，不启动同项目第二实例；保留用户原参数，默认内存限制不放宽。
# Acceptance
1. 8 个世界/距离字段保持请求值，计算生效值并正确重建。
2. Camera / Input 变化更新相机与运动而非重建；FreeYaw 两入口一致。
3. UI / 算法 / 渲染参数及时生效；输入不可通过非输入事件被改写，提示不支持的模式。
4. 真实 Unity 场景的运行回归，区分纯 C# 与人工 GUI 验收。
