# ST-G06 最小真实外部消费者验证

计划 V3 SHA 58961d4003a9bab70dc1204694da64075326a2487398fd51f7133063c26f2ecc；产品 patch 78280deb8ba962d1d640b52f9ad4ab94cefb44c73047979dcf36f9eb61e3c642。
使用真实StaticIngress → A24 context构造同一 WorldId / 两不同 SessionId 与8m/16m不同options（StartTick93/185,时基1000/2000、余量.25/.375）。
1. 实际 world/context Owner、两个 world 实例、getter稳定、Fish ProviderId/Kind、时钟和宽保真。
2. 真实动态位置注册两点(20,-12)/(-20,12)，闭几何半径0.25加安全余量，不贴边。手算8m:(2,-2),(-3,1)；16m:(1,-1),(-2,0)。前进Tick实际读取已发布格，与context宽一致；不进入静态包Import或T04故障路径。
3. 同WorldId不同SessionId的句柄仍不可跨读；非法空配置/宽度0、负、NaN、±∞/无效Owner、Session/容量零实际抛约定参数异常。
4. 真实编译正消费者引用同实际项目；七单宏非法操作（既有世界构造/伪造工厂/换world/改owner/改width/改init-only options/直接调用私有构造），真实拒于指定源码行/诊断。未创建Reference provider，不运行性能。
