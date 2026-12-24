# T04/T06 P00 门禁，单真 Fish 路线

V3 原子 47 卡 SHA efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726；Growth V2 SHA b379d96889b0ba6bebde65b7db3645841f50a84b07d3f7cc72839cac1ab910c8。原 S00/S01 活动参考提供器任务退役（仅历史），P05 的旧 Fallback 分项未来改为入口不存在，其他 P/I/G/O/X 状态域不变。当前全部未连接的活动产品卡拒绝，P00通过仅工具冻结，旧T04保留实际FAIL，不可提前宣布原子修复。

历史 v1 28断言10红、v2 30断言10红，读取已被冻结在 A11Growth/history 的原始文件，5 Fish 与5 Reference 红均保存，Reference仅作为原始史料、不运行。实际活动唯一 Fish 工厂实例一个，仅证真实类型、provider、初始时钟、上游链接与DLL身份，不执行预约/到期/性能，也不创建世界。排除 Vendor 历史源与测试；PRODUCT.sha256绑定当前实际运行源码（最终产品变化必须重新冻结）。SUITE.sha256绑定P00文件，不包含自哈希，外部已审预期SHA由调用者提供。不是恶意本地替换者的安全边界。

P-P00.HISTORICAL_V1 / V2、ACTIVE_ENUM_FISH_ONLY、ACTIVE_REAL_PROVIDER、PROVIDER_DLL、PINNED_FISH_LINK。P00只检查活动真Fish身份。N-P00错provider、plan/Growth/product/suite SHA、未知ID、0断言、没有实际故障marker、错误故障ID、错实际后端、未连接卡/已退休卡、无C2_ATOMIC_TEST符号均拒，exit2；不是产品mutant通过。实际负控卡稍后接入，须在真实产品故障注入时生成 marker，不接受CLI宣称注入已发生。P01/I01仅P00独立通过后解锁，真正产品行为仍待验证。

从W执行：dotnet run --project tests/Independent/T04T06/Independent.csproj -c Release -p:DefineConstants=C2_ATOMIC_TEST -- --card P00 --provider FishMMO --mode positive --plan PLAN --growth-plan GROWTH --product-sha SHA --suite-sha SHA --report NEW_OUTSIDE_JSONL
P00工具负控使用 --mode negative --probe zero-assertions|missed-marker|wrong-fault|wrong-actual-provider；这是把非法证据实际交给同一归档门禁，不能声称产品触发真实故障。
