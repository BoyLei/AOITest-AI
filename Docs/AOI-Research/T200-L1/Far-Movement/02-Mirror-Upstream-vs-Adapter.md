# 远处动态实体是否免维护？Mirror 方格、六边格与本地适配器

**结论：Mirror 的方格服务器 AOI 不给远怪维护移动桶，因为桶里存的是玩家连接。但它换来的是到期仍扫所有已生成实体，远怪并没有消失。项目里叫 Mirror 的客户端适配器做的恰好相反：它存怪物中心，有一个实体跨格就整表重填。两者不能共用性能数字。** 本次只核已有报告与固定版本源码，未执行产品、性能或 Mac 测试。

## 三条实际路径

**① Mirror 方格网络兴趣管理（上游 ff17fbda）。** 普通服务端 Update 只看时钟；默认每 1 秒，RefreshGrid 清空所有历史桶的集合（保留桶以便复用），用已认证且有主玩家的连接重新填表，未按上次格子跳过同格连接。RebuildAll 再遍历所有 spawned 身份；普通可见目标用自己的中心查周围 3×3 格连接，特殊可见性和 owner 由服务器另行处理。没有针对远怪或静态怪的维护档；空邻格只让结果集为空。中心位置沿 XZ/XY 投影、舍入，非真实 Body，更非摄像机视锥。周期带来进入/退出延迟和批处理峰值。[上游 Update / RefreshGrid](https://github.com/MirrorNetworking/Mirror/blob/ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8/Assets/Mirror/Components/InterestManagement/SpatialHashing/SpatialHashingInterestManagement.cs#L84-L140) · [OnCheckObserver / OnRebuildObservers](https://github.com/MirrorNetworking/Mirror/blob/ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8/Assets/Mirror/Components/InterestManagement/SpatialHashing/SpatialHashingInterestManagement.cs#L48-L74) · [RebuildAll 的全体循环](https://github.com/MirrorNetworking/Mirror/blob/ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8/Assets/Mirror/Core/InterestManagement.cs#L36-L50)。

```text
每帧若未到期：返回
到期：把有效连接按主玩家位置填入格表
对已生成实体：以它的当前格找到附近连接，再修订网络订阅
```

**② 同仓 HexSpatialHash2D（对照，不属于项目的 Mirror 实测项）。** 默认动态检查周期 1 秒，每轮取已跟踪身份清单并遍历，位置更新对动态全部执行、对标记静态者低频执行。动态先把当前中心换算为六边格；跨格才删旧桶、加新桶，同格不搬桶，移动距离超过阈值只更新缓存坐标。没有“离所有观察者远就不读坐标”的判断。连接一侧单独按位移阈值刷新缓存格；每连接读 7 个格重建候选集合，再遍历所有已生成身份重建关系。静态标志来自 Renderer 的 static batch，不是普适的游戏对象运动契约。最小位移、采样周期、点语义、有界地图都是直接用在客户端前要重验的条件。[周期循环 / 7 格](https://github.com/MirrorNetworking/Mirror/blob/ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8/Assets/Mirror/Components/InterestManagement/SpatialHashing/HexSpatialHash2DInterestManagement.cs#L125-L189) · [静态识别 / 同格 / 真搬桶](https://github.com/MirrorNetworking/Mirror/blob/ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8/Assets/Mirror/Components/InterestManagement/SpatialHashing/HexSpatialHash2DInterestManagement.cs#L192-L240) · [按连接核对观察关系](https://github.com/MirrorNetworking/Mirror/blob/ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8/Assets/Mirror/Components/InterestManagement/SpatialHashing/HexSpatialHash2DInterestManagement.cs#L277-L295)。

**③ AOITest 的 MirrorGridCandidate（项目修订 879f3fd1）。** 更新时比较当前/上次所有中心的 32 米格（发现首个跨格可以提前停止比较）。全体没跨格：仅替换最新 Bounds 快照并更新最大尺寸，不搬桶；只要有一个跨格：ClearNonAlloc + Populate，全体重填。可见区域与远近不干预这些分支。查询侧以最大实体尺寸扩张矩形，再对命中实体做真实 Bounds 相交。这才是旧实机 17,689 满移下更新/核心均值 1.829/2.323 ms 的对应实现，不是上游网络 AOI，也不是本次测时。[适配器 Update](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/TestMirror/MirrorGridCandidate.cs#L31-L86) · [中心查询与精筛](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/TestMirror/MirrorGridCandidate.cs#L88-L134) · [原 Grid2D 无单对象迁移](https://github.com/MirrorNetworking/Mirror/blob/ff17fbdad17dd9229a9fb1e1ffd7ee58ce33e1f8/Assets/Mirror/Components/InterestManagement/SpatialHashing/Grid2D.cs#L43-L102) · 历史同条件报告。

## 名字相近并不代表策略一样

**SpaceHash2** 是另一家独立的有界密集格点查询库，不是 Mirror SpatialHash 2D。上游按点插入，Clear 清密集表并回收活动列表，没有公开的按 ID Move/Remove、同格更新或定时器。只用公开 Add/Clear 维护粒子位置不能靠重复 Add；它会留下旧点或重复项。远近不改变上游维护成本。项目并未用它跑六算法 Unity 性能比较。[上游固定 hash2.cs](https://github.com/UnioGame/spacehash/blob/37ed62d9d829bd6bd038bbae7be6f614783560b4/src/hash2.cs#L18-L65) · 项目旧报告。

**Godot/Rust 服务端网络示例**作为交叉确认：每次广播从所有实体重建一次共享 SpatialGrid，多个连接共用；对各连接只检索退出半径附近，按旧可见集合应用进退滞回及按距离选择发送优先级。省的是重复建网与逐连接候选、发包，不是远实体的入格。这个公开 Rust 示例没有参与客户端 Unity 性能排名。[固定源码 broadcast.rs](https://github.com/Operatorr/godot-networking-poc/blob/1e2607e79742ba09fe50bcb010a81521458ea6bb/rust/server/src/net/broadcast.rs#L530-L657) · 项目旧报告。

## 对我们的可测启示（不是实现或性能结论）

优先试“保留已登记格集合，同格不动、跨格只差量更新旧/新桶”，用当前全扫或全重填作负载对照。若只有很少观察者，可再单独试“按观察者建粗索引，只有可能进入任一观察域时才激活精细维护”；这不等于删掉全部远怪的移动输入。必须让实体靠近、观察者移动/瞬移、尺寸增长、多格 Boss 和第二观察者均能在查询发布前触发正确结果；否则节省的是工作，也是漏查。只有能证明在下一次检查前不可能接近任一观察域，才可停掉远处的几何检查。

验收用连续同轨迹对照：分开记动态坐标读取/换格计算、实际桶增删、重建轮全体扫描次数、最坏重建帧及双观察者候选/真值。原项目、原生方格服务端、Hex 三者分账。仅查资料不发布提速比例。
