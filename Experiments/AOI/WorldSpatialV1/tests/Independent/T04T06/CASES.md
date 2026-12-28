# T04/T06 统一门禁：P00 + I01 + P01 + I02 + P03 + I03 + P04 + I04 + P05

V3 原子 47 卡 SHA efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726；Growth V2 SHA b379d96889b0ba6bebde65b7db3645841f50a84b07d3f7cc72839cac1ab910c8。原 S00/S01 活动参考提供器任务退役（仅历史），P05 的旧 Fallback 分项以真实公开入口不存在验证，其他 P/I/G/O/X 状态域不变。当前仅连接P00、I01、P01、I02、P03、I03、P04、I04、P05，其他36张活动卡和2张已退役卡拒绝，P00通过仅工具冻结，旧T04保留实际FAIL，不可提前宣布原子修复。

历史 v1 28断言10红、v2 30断言10红，读取已被冻结在 A11Growth/history 的原始文件，5 Fish 与5 Reference 红均保存，Reference仅作为原始史料、不运行。实际活动唯一 Fish 工厂实例一个，仅证真实类型、provider、初始时钟、上游链接与DLL身份，不执行预约/到期/性能，也不创建世界。排除 Vendor 历史源与测试；PRODUCT.sha256绑定当前实际运行源码（最终产品变化必须重新冻结）。SUITE.sha256绑定当前连接的独立测试文件，不包含自哈希，外部已审预期SHA由调用者提供。不是恶意本地替换者的安全边界。

P-P00.HISTORICAL_V1 / V2、ACTIVE_ENUM_FISH_ONLY、ACTIVE_REAL_PROVIDER、PROVIDER_DLL、PINNED_FISH_LINK。P00只检查活动真Fish身份。N-P00错provider、plan/Growth/product/suite SHA、未知ID、0断言、没有实际故障marker、错误故障ID、错实际后端、未连接卡/已退休卡、无C2_ATOMIC_TEST符号均拒，exit2；不是产品mutant通过。实际负控卡稍后接入，须在真实产品故障注入时生成 marker，不接受CLI宣称注入已发生。I01和P01在P00独立通过后分卡连接；完整真实原子Tick行为仍待验证。

从W执行：dotnet run --project tests/Independent/T04T06/Independent.csproj -c Release -p:DefineConstants=C2_ATOMIC_TEST -- --card P00 --provider FishMMO --mode positive --plan PLAN --growth-plan GROWTH --product-sha SHA --suite-sha SHA --report NEW_OUTSIDE_JSONL
P00工具负控使用 --mode negative --probe zero-assertions|missed-marker|wrong-fault|wrong-actual-provider；这是把非法证据实际交给同一归档门禁，不能声称产品触发真实故障。

I01 使用同样命令只将 --card 改为 I01：连接原样43唯一断言的 I01Case.cs，与实际 WorldSpatial.Handles.dll 绑定并核历史文件SHA。仅真实A01纯叶的注册预留、已提交读取隔离、撤销永久烧号、同/异ID复用、取消新预留、无效身份与代次耗尽；actualProviderIds=[]（N/A），不创建world或调度器，--provider FishMMO仅统一门禁输入，不是实际 I01 后端。非 Fish 请求仍拒绝。I01不验证I02、A24发布或T04修复。43断言必须全通过，真断言红写FAIL和精确标签、exit1；未知输入、缺源码、重复/缺断言或证据不匹配 REJECT exit2。

I01负控不是CLI探针：对隔离副本真实EntityHandleStore源分别注入三种既有突变（Abort回退发号水位、已提交ID查询错误读取working、已提交读错误读取candidate），重新冻结突变产品清单及对应测试清单，运行同一正式I01正入口，预期精确红 exit1：N-I01.ABORT_GENERATION_BURN、N-I01.COMMITTED_ID_ISOLATED、N-I01.CANDIDATE_NOT_READABLE。正常候选和两历史红证据均不修改，突变清单绝非正常产品冻结版本。I01 --mode negative 或 --probe 因未接真实统一故障注入入口而拒绝 exit2；不把拒绝算成产品负控通过。


P01 使用同样命令只将 --card 改为 P01；唯一实际入口为已提交的独立 T04P01/Independent.csproj 原样编译并执行其 all 参数，17组（其中16个真实已受理后的故障/版本边界检查）。共享项目以 ReferenceOutputAssembly=false 建立编译依赖，不复制、不修改原独立四叶及其断言。SUITE扩展绑定原四叶；子执行体与实际A24/A11 DLL的SHA写入报告。由原夹具真实世界报告17个Fish实例标识及16组真实原生Fish票和注入标记，统一门禁拒缺失/重复、错provider或零断言等；仅全部503唯一断言实际通过且子进程exit0为PASS，实际断言失败exit1为FAIL，不能把入口拒绝当真故障。P01已包含全部真实负向检查，--mode negative或--probe不另开假入口。先以 -c Release -p:DefineConstants=C2_ATOMIC_TEST 编译共享项目及同一原测试依赖；P01自身故障触发通过真实pending反射，未增加生产hook。只证明P01前置可判失败不消耗，不验证后置T04原子回滚；原v1两个Create误目标红证据保留，历史T04=UNRESOLVED_FAIL。


I02 使用同一命令将 --card 改为 I02：直接执行原样已独测/单审通过的I02Case.Run，真A01实体句柄存储。实际provider=N/A，未启动世界/调度器；统一输入仍必须FishMMO。使用 -p:DefineConstants=C2_ATOMIC_TEST 的真实条件化internal AfterCommitWrite hook，原测试证明MAP_REMOVE、MAP_ADD、SLOT_INSTALL及真实TryAdd冲突四个实际故障命中、恢复和不倒退代次。82唯一断言且四个实际命中标记均通过才有PASS；实际断言红exit1，门禁拒exit2，不把CLI探针当产品故障。I02同时不验证I03密集行、P01全事务或T04晚期回滚；I02首次接线时产品SHA与上一P01冻结相同，只扩suite；现行以PRODUCT重新冻结为准。普通Release hook缺失已由原I02独测保留编译反证，统一CLI没有测试符号仍拒；四种真实源码变异原独测精确红保留。

P03 使用同一命令将 --card 改为 P03：真正启动原样 T04P03 独测子程序 all，读取112唯一真实断言及实际退出码，绑定子程序和实际A24/A13/A11 DLL的SHA，原六独测源（含外部Access两叶）进入SUITE校验。两组真实分类器异常各准确命中一次，且四张物理Fish轮票回执、仅一次到期前分类、内部重载与原公开契约通过；旧T04仍UNRESOLVED_FAIL，不声称全事务修复。真断言红exit1，错绑定/未连接/非法路由/证据缺失REJECT exit2。P03产品源变更后已有连接卡各真实确认一次，未改产品的后续增量不重复运行同一闭包。

I03 使用同一命令改 --card I03，运行原样 I03Case.Run 的134唯一断言，并绑定实际A01/A02 DLL，真实两次swap、行映射及冷数据恢复、真实身份写后和append写后故障与重试，不创建世界，实际provider=N/A。统一门禁输入仅FishMMO，C2_ATOMIC_TEST真实内部hook必需；实际断言失败exit1，非法请求门禁exit2。I03首次接线时PRODUCT与P03逐字相同，其他已核连接卡不重跑。三真源变异原独测留档；统一入口定向实证其中一条真变异准确exit1，未启用X01或声称完整T04。

P04 使用同一命令改 --card P04，唯一真入口为未改的T04P04原独测子程序 all，实际712唯一断言，36入口×相位（18 API、受理/prepare），39个真实Fish夹具及原生票验证，36实际单次嵌套拒/旧态/正常提交并在Idle同输入真实成功，2异常恢复和Changed下一Tick。四原测试叶进入SUITE，实际子DLL、A24/A13/A11/A12与本次构建SHA一致；子真实断言红exit1、门禁拒exit2。完整历史T04仍红，P05等控制入口不验。此次产品实际变化，已连接兄弟各一次现行确认；I04下一增量只验新卡及真实变异。

I04 使用同一命令改 --card I04，运行唯一原I04Case.Run的125真断言，19实际写后/旧读/恢复/旧模式见证并绑定真实A03/A01 DLL。实际provider=N/A，统一请求仍仅FishMMO，不创建世界或开启X01。原普通构建hook缺席/精准友元2绿及真实外部编译拒保留。独立隔离源真实漏恢复published一行，经统一全case入口精确第60红 N-I04.INSTALL_FAULT_1.EXACT_OLD，原定向Fault2第21红不变，非CLI探针；真实断言红exit1、工具门禁exit2。PRODUCT逐字同P04，本增量不重复同SHA已有连接卡。

P05 使用同一命令改 --card P05：唯一真入口为未改的 T04P05 原独测子程序 all，实际321唯一断言；12组精确特殊控制×相位矩阵、8组真实未捕获异常及恢复、4组正式Changed与外部分类重叠、4组正常相位，28个真实Fish夹具及物理轮票验证。四原测试叶进入SUITE，实际子DLL/A24/A13/A11/A12与本次真构建SHA一致。真实断言红exit1；工具拒exit2，negative或额外probe不制造产品负控。原独立旧基线144断言35真实红（10精确控制红，其余2 CommitPending原绿）、作者原14夹具红以及其他卡真实变异历史冻结证据保留，不重复旧版构建。当前C08三产品源变化与P05重叠一叶，相对前一runner共三不同叶，因此PRODUCT重新冻结并对所有九个现行活动入口各真实确认一次；完整T04仍UNRESOLVED_FAIL，不提前验P02/P06/X01。
