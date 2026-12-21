# 独立复核
- ACE：ACCEPT（数据与选型范围）。5400 个唯一 run/比例/算法/tick，30 组日志均 oracle 180/180；重算 Core mean/P95/P99 与统计一致；同轮同移动比例六算法9项空间状态/租约计数完全一致，三次100%状态计数一致但耗时样本无重复；GC main 校准不可用记 NA，Frame GC 不是算法独占。每个比例六张截图 SHA 一致，不能声称六个独立图。
- 阿福：ACCEPT（实际共同圆形 AOI 和 GameObject）。代码双缓冲、逻辑 ID、动态租约、统一轨迹、真实计时与数据均复核；提示报告I/O异常可能造成伪PASS/影响恢复。阿飞修复：开跑 RUNNING、进度写完后才计完成组、先恢复设置并清运行状态，再写 CSV 后写最终报告；阿福再次静态 ACCEPT。若 RUNNING 都无法写入，读取方需核对新运行时间，不得用上次 PASS。实际注入文件I/O失败尚未运行；本次完整数据的成功路径有效。
- 最终 17个文件 CSharpGate 0 违规，Runtime/Editor 实际引用 C#9 编译通过。既有 Unity Editor 17:27 真实 23/23 参数回归通过（其中六算法/三模式 via SerializedObject，未实际移动 GPU/Pooled Mesh 场景）。待 Lei 确认。
