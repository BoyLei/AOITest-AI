# 强子｜增量网格正式工程合入及隔离复验回执

- Codex预检 CURRENT digest 46b2cb8320e73cfd / READ_RECEIPT_OK；三份新Editor测试及meta逐字节从隔离目录复制，未覆盖任何旧文件。测试SHA：核心75a8aa96f6e2e0dc509158549ef5f9a66f0996c64d7ba9bfcde9e157766a0d61；编辑态入口cc06b235f152d2a7e7571c09436e044515b115adfda144c546325de82c605742；集成07305c9dbd153fa616ac24d777f915e5061c30ce605570991b1f5ad0f4235349。
- 独立隔离最新版候选SHA91ddea2cdfed5591dd9a8be831d9607914a65a812418217818576b1dd8f334e1，直接复制当前正式项目的候选源，以 Mac 已安装 Unity 2022.3.62f3c1 的管理数学 CoreModule.dll + .NET10/C#9 重跑，退出0、118343断言/1843查询。报告 ManagedDllFinalCandidateTest.txt；此为**隔离算法测试，不是 Unity Editor 实机或性能测试**。旧隔离报告对应不同候选版本，见 TestPlan.md，不能替代最新版报告。
- change_gate capture 后严格检查因另一个代理并发写 Docs/DynamicLifecycle/module-review.md（已有工作区改动/不在强子范围）被拦；不绕过或放宽集合检查。针对三份自有新C#直接调用规范 CSharpGate 3/3零违规，逐项元文件及SHA与隔离来源一致，git diff --check通过。彪子独立使用真实Unity引用进行Runtime与Editor C#9静态编译0错误/0警告，三个新测试已经纳入编译。
- 真实Unity由狗子在同一个Editor串行调度。编辑态核心报告 UnityRegression.txt；PlayMode临时Demo集成报告 UnityIntegrationRegression.txt（15个检查）。记录见 Artifacts/IncrementalLooseGridRegression-20261222；尚未生成时不能声称Unity验收通过。
