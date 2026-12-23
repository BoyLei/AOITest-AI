# A02 · 作者自测与静态证据

## 作者自测（Release）

环境：macOS arm64，.NET SDK 10.0.404；命令（在工程根目录）：

```sh
dotnet run --project Experiments/AOI/WorldSpatialV1/Storage/Rows/SelfTest/SelfTest.csproj -c Release
```

结果：退出码 0，原始输出存于 `evidence/author.stdout`：

```text
A02 developer self-test PASS: 92964 assertions; seed=20261223
```

覆盖：生命周期与尾交换、连续创建/混合 churn、尺寸变化与旧代拒绝、冷热隔离与错误归属姿态拒绝、固定种子随机预言机（400 步）与逐行/冷热/姿态核对。作者自测不是独立验收。

## 全卡自研 C# 静态门禁

直接使用任务指定 14.0 检查器（同一命令检查全卡 5 个 C# 文件：产品 4 文件 + 独立测试 `Program.cs` 只读）：
```sh
dotnet $CSharpGateDll 14.0 ...
```

结果：退出码 0，`Checked C# files: 5; violations: 0`；原始输出存于 `evidence/static-gate.txt`。原 7 处产品 record 参数误报与 6 处自测字段命名违规已消除；独立测试文件未修改。

## 未在作者侧覆盖

- 独立测试与 7 个负控日志、`RELEASE.sha256` 及独立 `binding.json` 重绑由后续独立执行席在独测目录补齐；本卡未修改独测和他卡，不声称新修订已通过独测。
- 未做 Unity/PlayMode、A13/A14/A18/A21/A23/A24 集成、GC/性能测量；极端内存耗尽与双存储同业务 ID 场景未行为验证。
