# 复核
数据流：输入 → SelectedAoi 查询与 CapsuleLeases 圆盘差分 → AoiDemo 写 zone 变更 → AoiPresentation 更新颜色/轮廓。GameObject 只消费租约和状态；独立间接 GPU 命令只挂当前相机，退出模式/销毁即解绑。持久 Mesh 模式不是历史上每帧 DrawMesh 的版本。选定软件硬件条件：可选两 GPU 状态采样模式要求 R8/RGBAFloat；间接另要求 Built-in、实例化、Compute/Shader Model 4.5；不支持时保留当前模式。
阿福复核/实现 GameObject，强子复核/实现 GPU 路径。测试结果与限制见 module-tests.md；不得把短测视为长期无泄漏。
