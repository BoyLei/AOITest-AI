# Mirage NetworkProximityChecker：源码与设计拆解

作者：狗子｜2026-12-21｜作者稿（最终验收状态见 FinalReview-Afei.md）。AOITest HEAD `879f3fd`；原库固定 `417320dc45176947845cfd1d40fd0d6f269b0fed`，MIT；核对原文件 Git blob `023854da0158074ae2f76dfa593b6bcb0b8bd6a0` 一致。

## 1 架构图

```mermaid
flowchart LR
 A[NetworkIdentity 启停服务事件] --> B[NetworkProximityChecker 定时请求]
 B --> C[Identity.RebuildObservers 外围]
 C --> D[OnRebuildObservers]
 E[Server.AuthenticatedPlayers] --> D
 F[观察目标 Transform] --> D
 D --> G[新 HashSet 观察者集合]
 G --> C
 C --> H[网络观察关系变更 外围]
 H --> I[客户端逻辑实体]
 I --> J[Project3D 本地相机 AOI 独立]
```

本地图只确认 B、D 和调用 C 的入口；C/H 的集合差分及发送细节未收录，不是完整网络运行图。J 是项目接入上的职责区别，不是 Mirage 自带模块。

## 2 类图与数据结构

```mermaid
classDiagram
 class NetworkProximityChecker {
    +int VisibilityRange
    +float VisibilityUpdateInterval
    +bool ForceHidden
    +Awake()
    -RebuildObservers()
    +OnCheckObserver(player) bool
    +OnRebuildObservers(observers, initialize)
 }
 class NetworkVisibility
 class NetworkIdentity {
    +OnStartServer
    +OnStopServer
    +RebuildObservers(initialize)
    +transform
 }
 class INetworkPlayer {
    <<interface>>
    +Identity
    +HasCharacter
 }
 class ServerContext {
    +AuthenticatedPlayers
 }
 NetworkVisibility <|-- NetworkProximityChecker
 NetworkProximityChecker --> NetworkIdentity : 目标身份及位置
 NetworkProximityChecker --> ServerContext : 扫描已认证玩家
 ServerContext --> INetworkPlayer : 0..n
 INetworkPlayer --> NetworkIdentity : 玩家角色身份
```

证据 `Assets/AOITest/TestMirage/Editor/Vendor/NetworkProximityChecker.cs` 11–53、62–100 行。`ServerContext` 是图上职责名称，不是已验证原类名；本仓 `MirageShell.cs` 30–37、42–47、61–84 为最小测试替身：`FakeServer.AuthenticatedPlayers` 用 List，`NetworkVisibility` 外壳的事件、InvokeRepeating、RebuildObservers 都是空实现，不能用来宣称真实服务调度已跑。原始 `OnRebuildObservers` 入参明确为 `HashSet<INetworkPlayer>`（76行），与服务器内部 AuthenticatedPlayers 的具体容器类型区分。

## 3 核心流程图

```mermaid
flowchart TD
 A[OnRebuildObservers] --> B{ForceHidden?}
 B -->|是| C[不向集合加入任何观察者]
 B -->|否| D[缓存目标位置]
 D --> E{还有已认证玩家?}
 E -->|否| F[返回给调用方集合]
 E -->|是| G{非空且有角色?}
 G -->|否| E
 G -->|是| H[计算玩家与目标的三维距离]
 H --> I{距离严格小于 VisibilityRange?}
 I -->|否| E
 I -->|是| J[observers.Add player]
 J --> E
```

默认半径 10（int），默认更新间隔 1 秒（float）。Awake 将服务端启动/停止事件分别连接 InvokeRepeating（初始0延时）与 CancelInvoke；周期任务调用 Identity.RebuildObservers(false)，不直接发包。单玩家快速检查 OnCheckObserver 只判断 ForceHidden 和 `Vector3.Distance < VisibilityRange`，直接访问玩家 Identity，没有 null/HasCharacter检查；上层必须提供有效玩家。重建路径枚举已认证玩家并做非空、角色过滤，缓存目标 position 一次。`initialize` 参数没有被此切片读取；`ForceHidden` 返回 false 或早退但不会清空传入集合，调用方应提供待构建集合。原注释说玩家对象不对自己隐藏，但两个实际方法均无此豁免；如果外层存在所有者强制加入，须另查完整网络框架，不能从此切片推断。Vector3.Distance 使用距离而非显式平方距离比较，三维 XYZ，并非 XZ；严格 `<`，等于边界也不显示。

原创伪代码（重建路径）：

```text
if forceHidden: return
p ← target.worldPosition
for player in authenticatedPlayers:
    if player exists and hasCharacter:
        if distanceXYZ(player.character.position, p) < range:
            newObservers.add(player)
```

### 具体例子（配置范围 100m）

| x 距离 | 99 | 101 | 99 | 101 | 99 | 101 | 100 |
|---|---|---|---|---|---|---|---|
| 结果 | 在 | 外 | 在 | 外 | 在 | 外 | 外 |

七次采样共五次切换；没有目前可见状态作为输入，也没有第二半径，不是防抖。更新频率低可能减少可见性切换次数，但这并不构成空间迟滞，仍可能误过短暂进入。例：目标 x=1000，主玩家 x=0，远端角色 x=1000，创建新集合后只加远端角色；无角色和 null 被跳过。两者分别是不同网络玩家；不能表示同一玩家的两个相机。

### 登记 / 更新 / 查询 / 差分 / 复杂度

挂组件关联 NetworkIdentity；通过服务端启停设置周期重建。移动只改变角色/目标 Transform，不维护格子、树或倒排表。单对象重建扫描 P 个已认证玩家，最坏 Θ(P)，命中集合 K 个预计 O(K) 容量，HashSet.Add 通常均摊 O(1)；单玩家 `OnCheckObserver` O(1)。若 N 个有此组件对象在一轮都重建，则 Θ(NP)，实际成本取决于事件调度与更新周期，当前无完整外部调度证据。无 Physics spherecast；原代码注释中关于更快的陈述不是本次 benchmark。旧集合如何同新集合差分、发送 spawn/despawn 以及谁处理 owner 例外均未收入此片，未做验证。抽象差分可写 `new-old` 入、`old-new` 退（解释调用方职责，不声称本库外围具体实现）。

## 4 AOITest 验证与真实证据

`Docs/LibraryResearch/20261219/AOI-Network-Library-Results.txt`：2022.3.62f3c1 联合 FishNet/Mirage/Mirror 14/14，真实 Transform + 模拟网络壳。Mirage 贴边反复切换 5 次、位置平移改变判断、旋转无影响、独立预览观察者集合以及已认证/有角色和空对象过滤、严格边界、ForceHidden 两条原方法均生效。无 Transport、Camera render 或真实服务端启动/周期调度。现工程 `MirageAoiProbe.cs` 29–76 有独立菜单，README 明确此次写入后尚未独立执行，作者本轮未复跑。它未进入 17,689 实体 6 算法 benchmark，因此没有对应性能数值；不将历史联合14/14当作 Mirage 独立14项或实时毫秒数据。

## 5 Project3D 借鉴建议

不要引入 Mirage 作为客户端 AOI 核心；它的输入/输出是服务端目标对连接可观察的布尔/集合，既不输出空间查询，也没有预取、摄像机视锥和滞回。值得学习的是：缓存目标位置、直接遍历紧凑玩家数据集合、早退、明确角色资格与强制隐藏（但不能用网络资格替代客户端显示规则）。客户端版本应按每个 observer 维护三态、独立留场外壳、精确视锥和预取预算，状态更新同生命周期释放分离。线扫基线可以保留，但计算应读 Entity.Data.Pos 和逻辑 bounds，不扫描已实例化 Transform；不要为每个目标创建 InvokeRepeating。新增独立相机测试、边界折返、精确边界和未完全加载/退役目标测试。

## 6 证据索引
- `Assets/AOITest/TestMirage/README.md` 固定版本及原测试边界。
- `Assets/AOITest/TestMirage/Editor/Vendor/NetworkProximityChecker.cs` 22–35（参数）、37–53（生命周期）、62–68（单检查）、76–100（重建）。
- `Assets/AOITest/TestMirage/Editor/MirageShell.cs` 20–84（非原生网络环境）、`MirageAoiProbe.cs` 29–76（用例）。
- `Docs/LibraryResearch/20261219/AOI-Network-Library-Results.txt` 14/14 历史联合记录。
- 上游固定仓库：[Mirage](https://github.com/MirageNet/Mirage/tree/417320dc45176947845cfd1d40fd0d6f269b0fed)。
