# ST-G01 可独立验证纯值清单

批准合同 StaticObserver-Contract-Plan-v3.md SHA 58961d4003a9bab70dc1204694da64075326a2487398fd51f7133063c26f2ecc，§2 与 ST-G01。

- 从独立消费者引用真实 StaticIngress 项目；建立值 → 读取公开字段 → 调用真实 IsValid → 比较事先明确的真值。不构造 IAoiWorld、不检查包、宿主匹配或登记。
- P-G01.01: 8/16 m 同为合法；两个不同宽值须如实保存；格式1、XZ米、零原点、world mesh/exact analytic 承诺。
- P-G01.02: 其他正有限值（0.125、Double.Epsilon、Double.MaxValue）纯值均合法，不把 G04 后续几何计算溢出或 G06/G02 world 约束引入 G01；负零也是数值零。
- P-G01.03: 同一份正合法输入公开字段逐项保真（含原点、枚举），原值用作后续冻结匹配；不声称已验证 world/context。
- N-G01.01: 宽度 NaN、+∞、−∞、0、负零、−1，独立改变一项，均拒。
- N-G01.02: X 和 Z 各自非零正负、NaN、±∞，其余合法，均拒。
- N-G01.03: format version 0、−1、2、Int32.MaxValue，均拒；明确 v1 不接受未知版本。
- N-G01.04: 未声明轴 (0)、未知轴 (2)、无效负值，均拒。
- N-G01.05: 缺原形承诺 (0)、未知原形 (2)、无效负值，均拒。
- N-G01.06: default 全零值非法；缺原形、错轴等不被自动改为有效。
- N-G01.07: 受控变异移除 IsFinite/正宽/零原点/版本/轴/原形中的一个 guard，真实同一消费者每次执行 单项输入→首次断言精确落在相应 N-ID；不是故意编译失败或用替身。
- 执行与冻结：正、负输入均须正常 exit0；每个有效负控有至少一个真实产品断言；受控候选副本变异实际断言红返回 exit1；拒绝未知卡/模式/空断言、错 product/source/suite/assembly 的测试工具返回 exit2，不算产品负控。纯值 provider N/A（无实例、无 Reference/Fish，非双臂）。不声称 G02-G06 或全部静态世界通过，也不跑性能。
