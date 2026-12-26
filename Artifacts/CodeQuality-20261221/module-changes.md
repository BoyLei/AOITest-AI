# 本轮变更
- 新增 AOITest 项目 AGENTS.md 与 .editorconfig；全局文件未动。
- 25 个自研 C# 文件纳入检查，补显式访问修饰符、控制块、换行、类型中文职责注释及私有命名修正；保留第三方 Vendor、场景和序列化字段（只新增 cameraLocalPitch）。
- 将 AoiDemo 的 UI 与命令行 Smoke 代码放到同程序集对应 partial 文件，原组件 GUID 保留。未宣称已经完成全面职责重构。
- Camera Local Pitch 独立改变自身朝向，保持绕主节点轨道坐标不变；默认 0。
- Editor/Scene 视锥使用 DrawGizmo (Selected/NonSelected) 与 Handles.DrawAAPolyLine，近远面+四侧线、青色 3 px、始终过深度测试；要求 Scene Gizmos 总开关开启。
- 真实参数回归增加第 23 个字段；新报告名避免旧 Editor 测试误报。
- OriginalSource 保存 22 个既有自研源码的备份，不含 Unity Library，不创建新 Unity 项目。
