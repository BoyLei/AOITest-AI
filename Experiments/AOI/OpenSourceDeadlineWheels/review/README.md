# 失败证据
第一次适配测试集合没有用“两个世界各有一个数值全同的活票”来证实世界隔离。独立审查发现极端epoch饱和时Dispose依赖Reset→不能退役。保留原适配源快照（.txt，不加入任何构建）和负例日志。要看红：在新工作副本把LogicalDeadlineWheel.before.cs.txt替换module源码，运行facade-test。恢复当前源后正例/负例/随机比对均通过。