# 2026-12-21 AOITest 相机调试及自研 C# 整理
- Goal: 保留六种算法、三种渲染器和实体/租约机制，增加相机原地俯仰、Scene 常显视锥，规范化自研 C#。
- Module: AOITest 自研 Runtime/Core、适配器、Editor/测试；Vendor、Reference、原场景序列化/资源不改。
- Constraints: 沿用原字段名、核心算法、同帧显影、资产 GUID；不启动第二个同项目 Unity；不修改 Project3D 或全局配置。
- 最短调用链：Inspector -> Update 检测变化 -> CameraPose 计算绕主节点轨道位置 -> 叠加局部俯仰 -> Evaluate 重新计算真实视锥 -> LateUpdate 发布；Scene 绘制器独立读取相机当前视锥。
- 分类：格式/访问修饰/控制结构/注释为行为等价；新 cameraLocalPitch 单字段仅影响最终相机旋转，默认 0 兼容原行为；测试专用 Smoke 与 UI 分区，保留现有反射接口。
- 验收：原 22 参数回归、局部俯仰不改变位置且改变 forward、角度归零恢复、FreeYaw 关闭/开启、MeasureEvery 空闲关闭/开启的查询计数，Scene 编辑态常显绘制编译通过。Gizmos 全局开关仍由用户控制，手动视觉验收单列。
