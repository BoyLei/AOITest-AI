# A00｜局部验证
从 WorldSpatialV1 目录运行：

```sh
dotnet build Contracts/WorldSpatial.Contracts.csproj -c Release
dotnet run --project Contracts/Probe/ContractProbe.csproj -c Release
```

Linux .NET 10.0.100；非空实现方合同探针 27 项通过，输出包含 `PASS A00 AUTHOR CONTRACT_ONLY assertions=27 product=false`。仅 A00：编译真实的公共签名、运行示例假件；不等于 A23 后端、A24正式入口或整体功能通过。独立测试作者/HYF2使用单独输入、源码、输出和回执；独立失败不能用这里的自测顶替。原始作者日志见 evidence/author-selftest.txt。
