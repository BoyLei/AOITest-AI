# A04 验证和复现
云端 Linux SDK 10.0.100 / .NET10 Release，无网络依赖。于 Static 目录运行（dotnet 在PATH中；需要隔离SDK可由宿主指定其路径）：
1. dotnet restore SelfTest/Static.SelfTest.csproj --configfile SelfTest/NuGet.Config --disable-parallel
2. dotnet build SelfTest/Static.SelfTest.csproj -c Release --no-restore -m:1 /p:UseSharedCompilation=false
3. dotnet SelfTest/bin/Release/net10.0/Static.SelfTest.dll
结果见 evidence/author.stdout；构建0警告0错误。比较同一实际烘焙输入的全Large、混合、全普通三路：箱9、球5无四角、凹L真实占格、完整方环中心留洞、重复格去重、负坐标；重新加载、单体注销、同局部ID多场景、复制原几何、跨会话拒绝、异常整包拒绝与读包回调重入。
未测Unity/正式外观/性能。仓库原StyleGate只扫描 Assets 下的Unity工程(C#9)，对实验模块不能将“0个目标”当通过；这里是.NET10真实编译+功能断言。
