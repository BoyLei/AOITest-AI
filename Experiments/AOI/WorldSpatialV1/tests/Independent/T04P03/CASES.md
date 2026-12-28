# P03 非作者局部验收
V3 efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726，基线50b98d306a0ab465007018068aa9853b9e70649d，产品候选41497db6a55876ee33c726393fca89f1069e172c53cd192c22f714054747fc9b，仅真实A24 + A13 + Fish。独立测试编译真正A24，不造世界、轮、票；测试反射只读真实旧物理轮及A13登记快照，分类器通过公共IViewFootprint产生实际故障，不反射写。
- success：5实际格[-1..3]，可见3格、预载5格的真实分类器分别记录accept与prepare; prepare改变结果；Register/Update只取最终有效view每格逐次准确1次，分类时世界读仍旧时钟/版本。实际A13 V/U互斥且集合完整，公共单/批读和版本等价；被覆盖的旧更新/被取消的新observer预留不再分类；空后续Tick无分类。
- register-fault/update-fault：两真实Fish世界初始Tick80，有实际旧NativeWheel票及已有观察者。公共受理后切换真实分类器在指定格抛错，另接受真实InvalidateMotion/SetPosition；Tick81必须未写、返回Unchanged，旧版本、真实时钟、pose、原逻辑/物理票、实际桶、单批读、观察者/通知皆保持，旧预留释放。还原依赖后同Tick81真实再受理/提交，旧计划撤销、位置末态确认。基线同源实际复现原五红，不跑旧Reference或T04其它红。
- acceptance-fault：真实分类器在受理期抛错，Register默认、Update InvalidInput，不丢合法已入队位置写；真实单卡直接A13 resolver的异常返回false/no cells。
- access：真实A13实际反射确认两重载assembly-internal、唯一A24 friend；同源Access消费者用候选实际A13/Contracts dll，可信WorldSpatial.A24+INTERNAL_CALLS编译0，非可信同签名精确CS1503两处（公开ViewSpec重载可见），非可信普通public重载真实编译0。不是CS0122或没有类型/引用的空拒绝。仅分类冻结，不验守卫P04/P05、静态getter/P02或晚期T04回滚，不跑性能。
