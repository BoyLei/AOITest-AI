# ST-Z02 静态连续组合回放（独立公开消费者）

本测试以真实公开 IAoiWorld、IAoiStaticQueries、FishMMO 和 A17 DualStreamObserverBinding（真实 ZoneTransitionRecorder 和 StaticZoneTransitionRecorder）运行 17 帧连续轨迹。静态包输入包括 L 凹槽原形 world mesh、解析球及 36 格 Large 实体；两个 scene 复用局部 ID，另有同数动态 ID；两个独立观察者移动，动态坐标每 200ms 连续变化。所有静态格期望由独立几何或明确占格集合计算，动态测试实体的真实 A 安全余量和每采样格边界余度由测试数学保证。未使用产品查询结果推导预期区带/净差。产品返回的 handle/StaticKey 仅用于不透明身份绑定（核对真实场景、ID、世代与旧身份失效）。

从本目录运行（SDK 10.0.100，Linux Release）：

```sh
dotnet build StaticCombinedCampaign.csproj -c Release --configfile NuGet.Config
dotnet bin/Release/net10.0/WorldSpatial.Independent.StaticCombinedCampaign.dll
dotnet bin/Release/net10.0/WorldSpatial.Independent.StaticCombinedCampaign.dll --negative=fill-hole
dotnet bin/Release/net10.0/WorldSpatial.Independent.StaticCombinedCampaign.dll --negative=drop-static
```

- 正例须 exit 0。每帧记录公共版本、独立 model、期望与真实原始/Recorder 两流事件；提交前核旧四列表/单查，提交后核真实四列表/单查、完整键、会话/旧 epoch、A17 镜像，真实回调核同版四列表 Complete。独立静态/动态流水均可缺失而不吞另一流。
- 填 L 凹槽的负控仅改变第 2 帧预言机期望（包及产品不变），须 exit 1，首红 `frame.final.static.single`，frame 2。
- 丢静态事件负控仅模拟检查端少收到首个真实静态 Recorder 事件，须 exit 1，首红 `delta.A17.static`，frame 1。不冒称修改过产品或阻塞真实流。
- 仅真实粗态、占格/原形、通知和身份连续组合验证。此版真实 A21 driver 未公开静态 typed 精判入口；本测试不通过反射、伪造可信程序集名称或额外复制世界绕过，不代表完整 E08/A21 静态精裁剪验收。无性能计时、不改产品。

## A21 trusted 静态精判补充模式

在真正的 A21 程序集加入 `StaticObserverCampaign.Probe`，借用既有受信 E08 接线和真实 BoxPrecisionView。它只读同一 PublicAoiWorld 的已提交粗态/精判结果/缓存诊断，不造额外世界、不改变公共 AOI 合同。原17帧粗态和双流模式不变；单独运行：

```sh
dotnet bin/Release/net10.0/WorldSpatial.Independent.StaticCombinedCampaign.dll --precision
dotnet bin/Release/net10.0/WorldSpatial.Independent.StaticCombinedCampaign.dll --precision-negative-hole
```

正例实际 L 臂/凹洞/有限Y、球角、Large真实体积与完整格证明；同视觉版本缓存、同粗格新视域失效、无关动态版不清缓存、场景/观察者代次失效及新代独立、隐藏/foreign拒绝，检查粗态版本不写回、动态 B 不构建。负控仅把 L 凹洞的独立预期改成可见，须精准拒绝。不运行整套或性能。
