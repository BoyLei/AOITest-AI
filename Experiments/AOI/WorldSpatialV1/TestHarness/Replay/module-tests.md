# A19 验证和复现

作者自测在工程根目录执行（.NET 10.0.404，Release）：

```
dotnet run --project Experiments/AOI/WorldSpatialV1/TestHarness/Replay/SelfTest/SelfTest.csproj -c Release
```

实际结果：退出码 0；163 项断言全部 OK；输出摘要：

```
PASS 163 checks; M01 digest=a02d233a3741d2d6681902095ad43d662f2673955aa2fee3187596c480b08769; generated(1) digest=94f136343a783bf23db49bd42fa669c3fdd8804064b7cf4a319cc88322324730; truth(1)@160=3d4bd600fbdb6ba5e403b0a3df718e3cea07d8c458d9a54223ff22aab61b85b2
```

证据：`evidence/author.stdout` 保存完整程序输出；`SelfTest` 编译 0 错误。首次编译失败为自测内部局部变量重名（CS0136），已修正后重跑通过。

覆盖：

- M01 固定轨迹逐点手算真值：1→10 后 200ms 实际 x=2，再 10→20 后 300ms 实际 x=2.5，转向后 400ms x=2；负控把第二条指令起点写回出生点/旧目标，连续性审计在 tick 200 拒绝。
- 固定显式瞬移：仅 tick 100 豁免且后续从瞬移后位置续行；未标注的归零跳变被拒绝；粗略区带随瞬移变化。
- 固定死亡/同槽重生：旧世代 NotFound 永久保留、新世代新句柄出生时刻和位置独立，观察者净变化正确；旧/新生命期连续性分别核对。
- 完整种子：0、1、2^32、2^32+1、long.MaxValue 均可生成且同种子流/逐帧摘要一致；1 与 2^32+1 在流、初始位置和真值摘要不同；负数种子拒绝。
- 四类帧：首帧/普通/第 80 帧集中续签（多个运动事件）/第 160 帧真实同刻到期（多个真实到期、无续签且坐标冻结）均按实际输入与真值核对。
- 独立几何：球 5 格且排除四角格、盒 9 格、正边界格包含正侧、负坐标 floor、局部中心偏移；精裁剪 oracle 与粗区带分离（粗 Visible 但精细不相交），负坐标闭角距离与角格反例。
- 独立真值一致性：逐帧从几何/集合重算粗带，与 ReplayTruth 全量比对；净变化逐观察者与相邻帧区带差集比对；验证格排序去重与死体空格。
- 身份合法域：正世界/会话、槽位 0 至 int.MaxValue、世代 1 至 long.MaxValue 合法；默认、零/负世界会话、负槽位、非正世代、跨世界句柄拒绝。
- 坏输入负控：构建参数、坐标/速度 NaN/Infinity、负速度、非法体型/视域、重复初始身份、越界时刻、有效期不晚于接收时刻、死体/未知实体事件、重复死亡、重复存活业务 ID、旧句柄复用、未知观察者、集中续签/真实到期标注数量不符、负种子等全部抛出指定异常。
- 摘要敏感：额外观察者更新事件使流摘要变化；分叉前帧输入摘要不变、分叉帧输入摘要变化；种子绑定到每帧；真值摘要确定且随分叉帧变化。

门禁：`change_gate.py check --project <工程> --baseline <工程外基线> --allow <本卡 18 个新增文件> --dotnet <dotnet> --checker <CSharpGate.dll> --language 9.0` 输出 `Checked C# files: 11; violations: 0`、`CHECKER_EXIT=0 FILES=11`、退出码 0。仓库 `Tools/CSharpStyleGate -- .` 报告的 4 项违规全部位于基线已有的 Assets 文件，不在本卡变更范围，未修改。

未验证：未代跑 HYF 独立测试；未接产品 AOI/调度/桶/表现层；未做 Unity 或性能验证。预检客户端全局入口为 STALE（exit 2），已记录且按当前可信正文继续。
