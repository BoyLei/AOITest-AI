# TestFishNet
- 固定版 0b89e8b3ccde4ed4ac9dbde77ba47a78e664584a，Apache-2.0；原文件 `Editor/Vendor/DistanceCondition.cs` Git blob `264d1f398508e9666d77ee14096164180774515e`。
- 本工程 Editor 菜单：`AOITest > Network diagnostics > FishNet exact source`，调用真实上游 ConditionMet，真实 Unity Transform，连接壳为夹具；包括 100/110m 双阈值、贴边防抖、不同观察者与同一连接 owned objects 合并。
- 此 Editor fixture 在现工程写入后尚未独立执行。历史同源 Unity 2022.3.62f3c1 网络对照合计 14/14（同级旧隔离工程 `AOI-Network-Library-Results.txt`），不是本轮通过。
- 不注册 40k 下拉：按网络连接对点状持有对象做距离判断，无矩形空间候选查询。
