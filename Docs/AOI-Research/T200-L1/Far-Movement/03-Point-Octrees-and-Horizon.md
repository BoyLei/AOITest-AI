# 远处动态实体仍要维护索引吗？两个点八叉树与 Horizon 网格的源码对照

**结论：无一按“离玩家远”自动跳过移动更新。** AOITest 接入的 UnityOctree 与 NetOctree 是中心点树；中心一动，即使实体还在原叶子，也从树中删旧点、加新点。Horizon 的 AOITest 适配器能少搬桶：真实外包盒占据的整块格区没有变，就不写成员关系。但它仍遍历快照、计算新旧格区。这是两种不同的成本：更新索引与发起查询。

核对范围：项目固定快照 `163ecd2af37ba912abfd963e9f68dcabf8b9050e`，逐一核上游固定版本。只读源码，未改项目、未跑性能；不从查询剪枝推断更新节省，也不将上游未接入的不同算法当作项目实现。

## 两个点八叉树：同一叶子也会重插

[UnityOctreeCandidate.Update / Query](https://github.com/BoyLei/AOITest-AI/blob/163ecd2af37ba912abfd963e9f68dcabf8b9050e/Assets/AOITest/TestUnityOctree/UnityOctreeCandidate.cs#L78-L208) 与 [NetOctreeCandidate.Update / Query](https://github.com/BoyLei/AOITest-AI/blob/163ecd2af37ba912abfd963e9f68dcabf8b9050e/Assets/AOITest/TestNetOctree/NetOctreeCandidate.cs#L78-L219) 均由调用方提交整批快照。遍历每个槽，前后都是死槽就跳过；中心完全相同的活体不搬树（尺寸仍随快照更新）；中心不同走按旧中心的 Remove 和按新中心的 Add。旧点删除失败或总数不一致则走重建。最后整批 Array.Copy；有死生或尺寸变化，另扫存活对象更新最大半对角线。没有按远近分级，也没有静态树、动态树两套。

伪代码：`遍历槽 → 活且中心不变：跳过树操作；否则若旧活，删旧；若新活，加新 → 发布新 Bounds 快照`。常态不是全树重建，也不是每个实体每渲染帧必重插；是每次收快照都扫描，只有中心移动的活体才做删、加。树内旧中心指引递归路径，删除可以合并，插入可能分裂或扩根，这些并非每次必发生。

查询走另一条路：用查询体半对角线＋最大实体半对角线＋舍入余量查询附近中心，再用本帧真实 AABB 包含/相交语义作精筛。这样大体型不漏，但一个很大的实体会放大所有查询。Unity 固定版本以节点盒最近点平方距离剪枝；NetOctree 固定版扩节点盒判包含，随后对节点对象算真实距离。两者都不会因观察者远而减免旧点删新点加。若只不更新树的点，应用层又按旧中心做近邻剪枝，仅在末尾换新 B 精筛会漏掉从远处进入的实体。

[Unity 原始 PointOctreeNode：GetNearby / SubRemove](https://github.com/Nition/UnityOctree/blob/bbc473571c8a0879024077a928ca658a52ecbd99/Scripts/PointOctreeNode.cs)；[NetOctree 原始点树节点](https://github.com/mcserep/NetOctree/blob/e07fc3049d6fc1498f042951483d394d0642ed5a/Octree/PointOctreeNode.cs)。两库虽也提供 BoundsOctree，不能把其“loose”套到本项目选用的 PointOctree。

## Horizon：只有格成员的差异才写桶

[HorizonGridCandidate.TryGetRange、ChangeCells 和 Update](https://github.com/BoyLei/AOITest-AI/blob/163ecd2af37ba912abfd963e9f68dcabf8b9050e/Assets/AOITest/TestHorizon/HorizonGridCandidate.cs#L62-L152) 用真实 B 的左下、右上算完整 XZ 格范围（8 m 格）。伪代码：`旧范围 == 新范围 → 不碰桶；否则删 旧−新，加 新−旧；发布新快照`。中间重叠的格不写；实现通过遍历旧/新矩形并跳过交叠格，不是只访问新增行列。全槽仍扫描，在正常存活路径算两次范围；登记范围不变也并不意味着实体真实位置没有更新。超过 1,024 格的超大体另走未索引表精查。

[查询](https://github.com/BoyLei/AOITest-AI/blob/163ecd2af37ba912abfd963e9f68dcabf8b9050e/Assets/AOITest/TestHorizon/HorizonGridCandidate.cs#L155-L220) 先用 XZ 外接圆枚举候选格，跨格实体按 ID 去重，用最新 B 做精确三维相交；大查询/异常输入回退线性。上游 [WorldGrid](https://github.com/OxygenButBeta/O2.Horizon/blob/9b94b4eb532ba4c49a6da0f6071d96f43f283e0e/Runtime/WorldGrid.cs) 只提供格坐标与圆/线段格枚举；实体桶、差集维护在我们的适配器，不是流送器按相机远近更新远处动态实体的证据。

## 对当前 AOI 的启示

先分开统计三个量：本帧访问的槽数、实际计算占格范围的次数、格成员增删次数。即使“少登记”成立，前两个也可能完全不变。若要连前两个一起省，可测试由普通运动的有效期/变更事件产生到期 ID，只遍历脏/到期实体；其保守登记必须能覆盖整个承诺的真实运动范围，强制位移、改向、尺寸和代次变化必须在查询前修正。没有这种保证就继续维护，不能仅凭很远就冻结索引。这个假设须单独验证，不能报作已测优化。

另一条等价实现候选是区域级保守粗桶＋进入观察范围前补全精确索引。每个观察者（包括远端观战、小地图）都要覆盖，查询跳变/瞬移和大实体多格不能漏。它不是上述三个现有适配器的已有能力，不在本轮修改范围。
