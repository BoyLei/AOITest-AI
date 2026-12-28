# ST-C00 只读独立运行器门槛

仅本卡已实现。所有60个计划ID来自批准的 V3 文件；除 ST-C00 外其他59个 ID 均拒绝，直至实际非作者产品路径和用例在后续卡中单独冻结。没有替身 AOI world、假provider或性能测试。C00的 provider 请求只批准合法选择；实际列表空（N/A），不是双臂验收。未来真实候选应从实际实例获取 provider ID，并由实际受控 fault marker 而非参数宣称注入。

从当前唯一隔离 worktree 的 WorldSpatialV1 目录运行。经独立方提供已核的冻结 plan 路径、不可复用的证据目录，并在环境设定：
- `C2_STATIC_EVIDENCE_ROOT`：候选工作树之外的已授权原始证据目录（报告必须直接位于该目录且全新）。
- `C2_STATIC_PLAN`：原 V3 合同文件，实际 SHA 必须是已批准的 58961d40…2ecc。
- `C2_STATIC_BINDING`：`FreezeBinding.py --root ... --plan ... --out ...` 生成的冻结源/测试列表与实际 Release 运行器程序集 SHA（先编译，文件不可覆盖）。
- `C2_STATIC_BINDING_SHA256`：冻结时单独记录的绑定文件完整 SHA，不能运行时重生成来迁就不同源。

```sh
dotnet run --project tests/Independent/StaticV2/Independent.csproj -c Release -p:DefineConstants=C2_STATIC_TEST -- --card ST-C00 --provider both --mode positive --report "$e/ST-C00-positive.jsonl"
dotnet run --project tests/Independent/StaticV2/Independent.csproj -c Release -p:DefineConstants=C2_STATIC_TEST -- --card ST-C00 --provider both --mode negative --report "$e/ST-C00-negative.jsonl"
```

退出0仅表明本卡工具验证通过：positive 6 断言、negative 10 个断言（二次确认真实门禁拒绝指定输入）。退出2=拒绝请求/输入/证据，不得作为未来产品负控命中。计划未来约定的产品变异预期退出1仍属后续真入口的卡，不在C00虚造。受控 `--guard-probe missing-marker|zero-assertions|wrong-failure|wrong-provider` 只用于把无效收据直接交给真实门禁，必须拒绝。坏SHA、未知ID、未实现ID均走实际 CLI 独立验证。源叶清单通过Git跟踪和未忽略新文件发现实际 AOI 生产 C#/项目/编译配置；退休测试、bin/obj/evidence 不作生产叶，独立套件单列。未来计划增加依赖时需补足源清单规则并重新冻审。每次report路径必须新建，不覆盖旧回执。当前冻结产品范围为 WorldSpatialV1 的通用运行时代码以及真实 A11 链接的 M1/Reference/FishMMO 三源；历史研究、Benchmarks、旧功能驱动不伪称运行时代码。验证实际项目 XML 显式 Compile/ProjectReference，包含简单末级 *.cs 展开；任何未绑定叶、未审的项目表达式或隐式编译范围拒绝，后续新增真实依赖须在卡门槛内更新。

独立黑盒入口（生成绑定、构建实际程序集、逐条断言退出码、保留拒绝的原始输入/输出）：
```sh
python3 tests/Independent/StaticV2/VerifyC00.py --root "$I" --plan "$C2_STATIC_PLAN" --evidence "$NEW_EXTERNAL_EVIDENCE"
```
该指定路径必须不存在。报告包含所有实际命令、环境绑定参数、退出码和拒绝后状态。拒绝覆盖旧证据；禁止将报告写入候选工作树。
