# Unity Netcode for Entities：Ghost 距离重要性机制

作者：狗子｜2026-12-21｜作者稿（最终验收状态见 FinalReview-Afei.md）。基线 AOITest `879f3fd`；官方样例固定 `5f77d4d2ac20d9367506e2ec49bd5618cd21756c`，Unity Companion License。样例要求 Unity 6000.7.0b10 / Entities 6.7.0 / Netcode 7.2.0，而当前验证工程 Unity 2022.3.62f3c1。源码静态分析，**未安装、未运行**，不在实际六算法 benchmark 中。

## 1 架构图：按距离提高同步优先级，而非 Renderer 显隐

```mermaid
flowchart LR
 A[EnableImportance singleton] --> B[UpdateConnectionPositionSystem]
 C[NetworkId 且缺少位置的连接] --> B
 B --> D[GhostConnectionPosition]
 B --> E[GhostImportance 和 TilingConfiguration]
 E --> F[分区 SharedComponent 契约]
 D --> G[Ghost 发送系统 按连接和 chunk 缩放优先级]
 F --> G
 E --> G
 G --> H[有限带宽 snapshot]
 H --> I[客户端获准逻辑实体]
 I --> J[独立相机 AOI 和表现管理]
```

B/D/E 确认自固定示例代码；F/G/H 是官方旧版文档解释的对应机制，7.2.0 完整包源码未收入 AOITest，不宣称验证其内部具体算法。J 是 Project3D 职责边界，非官方示例自带。

## 2 类型关系（ECS 为组件与系统，不是传统 OOP 继承树）

```mermaid
classDiagram
 class UpdateConnectionPositionSystem {
    <<struct ISystem>>
    -EntityQuery m_NetworkIdsWithoutGhostConnectionPositionQuery
    +OnCreate(state)
    +OnUpdate(state)
    +OnDestroy(state)
 }
 class EnableImportance {
    +Enabled
    +TilingConfiguration
    +UseBatchedImportanceFunction
 }
 class GhostImportance {
    +BatchScaleImportanceFunction
    +GhostConnectionComponentType
    +GhostImportanceDataType
    +GhostImportancePerChunkDataType
 }
 class GhostConnectionPosition
 class GhostDistanceData
 class GhostDistancePartitionShared
 class GhostDistanceImportance {
    +BatchScaleFunctionPointer
 }
 class GhostDistancePartitioningSystem {
    +AutomaticallyAddGhostDistancePartitionSharedComponent
 }
 UpdateConnectionPositionSystem --> EnableImportance : read singleton
 UpdateConnectionPositionSystem --> GhostImportance : create or destroy
 UpdateConnectionPositionSystem --> GhostConnectionPosition : add to queried entities
 UpdateConnectionPositionSystem --> GhostDistancePartitioningSystem : toggle automatic addition
 GhostImportance --> GhostDistanceImportance : optional function pointer
 GhostImportance --> GhostConnectionPosition : readonly per connection type
 GhostImportance --> GhostDistanceData : readonly config type
 GhostImportance --> GhostDistancePartitionShared : readonly per chunk type
```

这些名字均来自本地固定样例 `Reference/TestUnityNetcodeEntities/Upstream/NetcodeSamples/Assets/Samples/HelloNetcode/2_Intermediate/09_Importance/UpdateConnectionPositionSystem.cs.txt` 9–74 行。`EnableImportance` 类型的完整字段声明未收录，只列样例实际读取的成员。`GhostDistanceData` 和 `GhostDistancePartitionShared` 的 7.2.0 内部字段未收录，不猜具体布局和网格索引形式。Sample system 与官方包中的其他类型之间是调用和配置关系。

## 3 流程图：真实样例的初始化、开关和登记

```mermaid
flowchart TD
 A[ServerSimulation OnCreate] --> B[Require EnableImportance]
 B --> C[Query NetworkId AND NOT GhostConnectionPosition]
 C --> D[OnUpdate: 读取开关与 GhostImportance singleton]
 D --> E{开关与当前是否存在不一致?}
 E -->|否| H{Enabled?}
 E -->|是| F{开关打开?}
 F -->|是| G[创建 tiling singleton 和 GhostImportance; 关闭自动添加分区组件]
 F -->|否| I[销毁 importance singleton; 恢复自动添加]
 G --> H
 I --> H
 H -->|是| J[为查询匹配连接增加 GhostConnectionPosition]
 H -->|否| K[结束本轮]
 J --> K
```

样例 17–25 行规定只在服务器模拟 World 执行并等待 EnableImportance。Query WithAll<NetworkId>().WithNone<GhostConnectionPosition>() 查缺失位置的连接，而非扫描所有怪物。31–59 行按开关与 singleton 存在性的差异创建/移除配置；40 行仅 `UseBatchedImportanceFunction` 为真才给批处理函数指针，否则 default；不能推导 false 时一定具体如何评分。51–57 行切换 `GhostDistancePartitioningSystem.AutomaticallyAddGhostDistancePartitionSharedComponent`，关闭后不会由该自动机制加共享分区组件；本片未提供替代添加逻辑，不能假设整个 sample world 都没有分区。61–67 行开关为真就批量添加连接位置组件。注释明确示例玩家在默认原点固定，真实移动需每帧写 `GhostConnectionPosition`。关掉开关只销毁 importance singleton 并恢复自动添加；没有删除既有 `GhostConnectionPosition`，这点不能误画成退订连接。OnDestroy 恢复自动添加标识。

原创伪代码：

```text
if enabled differs from hasImportanceSingleton:
    if enabled:
        create global tile config
        attach importance component with connection/config/shared type metadata
        optionally set batch scaling function
        disable automatic shared partition addition
    else:
        destroy importance singleton
        restore automatic addition
if enabled:
    add position component to connections that lack it
```

### 距离权重解释与具体例子

旧版 [Unity 官方机制文档 1.0.17](https://docs.unity3d.com/Packages/com.unity.netcode@1.0/manual/optimizations.html#importance-scaling) 说明：以 Ghost 类型的基础重要性与数据年龄为基准，通过每个连接、每个 chunk 的数据做可配置缩放；以有限 snapshot 带宽先发重要数据，未发实体下个 tick 可因年龄获得更高优先度。距离配置定义 tile 大小及边界，SharedComponent 让空间同组对象共享 chunk；变更共享组件会搬迁实体，因此频繁移动跨 tile 有代价。这里只引用旧版概念作为示例解读，7.2.0 文档入口未取到，实际 7.2.0 精确权重、边界参数、批处理内部算法、排序方式均未核实。

示意：一个连接位置位于 A 区，A/B 两块各有 100 个 Ghost；带宽只能容纳部分快照，假设其它条件（年龄、基础重要性）相同且近距离权重高，则 A 优先；B 尚未发送不等于从客户端删除、更不等于 Renderer 隐藏。稍后年龄可能提高其发送顺序。若启用另一机制 GhostRelevancy（旧版 API 字段：模式和 `(connection, ghost)` 哈希映射），白/黑名单改变可复制资格，相关关系关闭会触发客户端 Ghost despawn，却不表示服务器真正销毁。具体 7.2.0 复制差分未看见，不将该旧版文档当样例已运行的行为。

### 数据更新、复杂度及分区边界

本片配置阶段仅批量匹配缺位置连接，匹配数 C 时新增 C 个组件，结构变更耗时取决于 ECS 存储；不能宣称精准 O(C) wall-clock 或无 GC。官方旧版是 chunk 粒度优先级，对 M 个连接、每连接需要评分的 chunk 数 K，评分工作量概念为 M×K（若每对一次）；批函数、chunk排序、分区重建和传输成本 7.2.0 未测，不给库的具体复杂度公式。没有矩形查询返回 EntityId、三态可见和明确 AOI 边界防抖；不把 tile border width 字段直接等同滞回。用户原方案的 AOI 资源优先级、占用预算可借概念，不能推定 NetworkSnapshot 就是加载预算。

## 4 证据及适配限制

`Reference/TestUnityNetcodeEntities/README.md` 原调查明确阻塞。项目实际声明 `ProjectSettings/ProjectVersion.txt` 第1–2行 Unity 6000.7.0b10，`Packages/manifest.json` 6–7、12 行分别 6.7.0 和 7.2.0。旧版官方 [Unity 2022.3 手册](https://docs.unity3d.com/cn/2022.3/Manual/com.unity.netcode.html) 列出的历史兼容分支是 1.0/0.x，这不表示固定的 7.2 示例可编译。当前仓库保留非导入 `.cs.txt`，没有 selector，0 次运行、无 CPU/GC/吞吐数据，不能算测试失败的算法或与六算法比较。下载专用 Unity 6.7 测试环境要另立范围，当前不升级用户项目。

## 5 Project3D 建议

有价值的是数据与表现解耦、有限预算和根据重要性与等待时间决定优先级，以及共享空间分区降低查找成本的思想。不要依赖 DOTS/Tiling 绑定现阶段实体生命周期：本项目以逻辑坐标和句柄为权威，AOI 和视锥联合判定、独立三态、有限预取队列。优先级可分主屏需要、归位保温、预计进入与普通预览，再用等待时间防长期饥饿；确保近场必需物体优先又不让过时请求越级。真实服务端权限控制和客户端局部显示两层不同。

## 6 依据
- [官方固定样例](https://github.com/Unity-Technologies/EntityComponentSystemSamples/tree/5f77d4d2ac20d9367506e2ec49bd5618cd21756c/NetcodeSamples)。本仓 `Reference/TestUnityNetcodeEntities/Upstream/NetcodeSamples/Assets/Samples/HelloNetcode/2_Intermediate/09_Importance/UpdateConnectionPositionSystem.cs.txt` 9–25（查询与World）、28–59（配置）、61–73（位置组件与销毁）。
- [官方 1.0 优化文档](https://docs.unity3d.com/Packages/com.unity.netcode@1.0/manual/optimizations.html)：Ghost Relevancy、Importance Scaling、Distance-based importance，旧版非固定7.2 实现凭据。
- [旧版 GhostRelevancy API](https://docs.unity3d.com/Packages/com.unity.netcode@1.0/api/Unity.NetCode.GhostRelevancy.html)（模式与 NativeParallelHashMap 字段）。
- `Reference/TestUnityNetcodeEntities/README.md`、固定 manifest/project version 与 License。
