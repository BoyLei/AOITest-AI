# TestMirage
- 固定版 417320dc45176947845cfd1d40fd0d6f269b0fed，MIT；原文件 `Editor/Vendor/NetworkProximityChecker.cs` Git blob `023854da0158074ae2f76dfa593b6bcb0b8bd6a0`。
- 本工程 Editor 菜单：`AOITest > Network diagnostics > Mirage exact source`，调用真实上游 OnCheckObserver 和 OnRebuildObservers，真实 Unity Transform，服务器壳为夹具；包括单阈值贴边、独立观察者集合、空/无角色过滤和 ForceHidden。
- 此 Editor fixture 在现工程写入后尚未独立执行。历史同源 Unity 2022.3.62f3c1 网络对照合计 14/14（同级旧隔离工程 `AOI-Network-Library-Results.txt`），不是本轮通过。
- 不注册 40k 下拉：按服务器连接做单半径可见性，无矩形空间候选查询。
