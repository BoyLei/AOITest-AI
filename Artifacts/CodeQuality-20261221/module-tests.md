# 本轮测试
- Roslyn 语法检查实际运行：25 自研 C# 文件，0 violations（StyleCheck.txt）。
- 故意违规模拟文件：退出 1；合规模拟文件：退出 0。详见 CheckerFixtureBad.txt。
- 使用本工程 Unity Bee 实际引用及 C#9 参数，以现有 SDK 编译至独立 Artifacts/Compile：Runtime/Editor 两者退出 0，无编译错误。没有覆盖 Library 或修改第三方。
- 既有 22 字段真实 Unity 回归于 2026-12-20 16:21 通过，不能当作今天 23 字段通过。
- 本轮新增实际运行测试请求 Artifacts/ParameterAudit/RunRequested-CameraPitch.txt；只由新编译版本识别，报告 UnityCameraAndParameterRegression.txt。Mac 前台是 Stars-X，AOITest 现有 Editor 尚未导入，不能误启动第二实例、不能声称现已运行通过。
