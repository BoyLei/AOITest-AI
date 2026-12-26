# Luanti：服务器 ActiveObject 全扫描与 known-set 差分
**旺财｜2026-12-21｜作者稿（最终验收状态见 FinalReview-Afei.md）。** 实际重新读取上游 [固定提交36519992665afd7e4f25678a8406d16150e7870b](https://github.com/luanti-org/luanti/tree/36519992665afd7e4f25678a8406d16150e7870b)，server.cpp blob=4d6e8499b12c7325db94992f5d5020e98d2e39f2 与本地既往记录一致。LGPL-2.1-or-later。AOITest HEAD879f3fd，`Reference/TestLuanti/README.md` 仅静态参考，不安装、不复制源码、不跑原生或 Unity。
## 1. 架构图
```mermaid
flowchart LR
    S["Server：服务器 step"] --> R["RemoteClient：m_known_objects"]
    S --> E["ServerEnvironment"]
    R --> A["SendActiveObjectRemoveAdd"]
    E --> A
    A --> X["getRemovedActiveObjects：遍历已知集合"]
    A --> Y["getAddedActiveObjects：遍历全体活跃对象"]
    Y --> M["server::ActiveObjectMgr"]
    M --> C["ModifySafeMap：u16 ID→SAO unique_ptr"]
    X --> F["距离 + isGone + effective observers"]
    Y --> F
    F --> D["added/removed 差分"]
    D --> K["更新 known set / m_known_by_count"]
    K --> N["TOCLIENT_ACTIVE_OBJECT_REMOVE_ADD + 初始化"]
```
服务器每 step 使有效观察者缓存失效，锁环境与 client list，逐个检查达到 DefinitionsSent 的合法客户端和 PlayerSAO（server.cpp L848–881）。此机制是复制网络对象列表，不等于体素 mapblock 的加载激活区域，也不是摄像机 culling。无增量空间索引的证据：ActiveObjectMgr 的 Add 查询明确枚举全体活跃对象，不要把 Luanti 全引擎的其他空间组织误归到这一接口。
## 2. 真实类图及成员
```mermaid
classDiagram
    class Server {
      +SendActiveObjectRemoveAdd(client,playersao)
      +SendActiveObjectMessages()
    }
    class RemoteClient {
      +set~u16~ m_known_objects
    }
    class ServerEnvironment {
      +getAddedActiveObjects()
      +getRemovedActiveObjects()
      +removeRemovedObjects()
      +invalidateActiveObjectObserverCaches()
    }
    class ActiveObjectMgrBase {
      #ModifySafeMap m_active_objects
      +getActiveObject(id)
    }
    class ServerActiveObjectMgr {
      +getAddedActiveObjectsAroundPos()
    }
    class ServerActiveObject {
      +u16 m_known_by_count
      +getBasePosition()
      +isGone()
      +getEffectiveObservers()
      +isEffectivelyObservedBy(player_name)
    }
    class PlayerSAO {
      +getWantedRange()
    }
    Server --> RemoteClient
    Server --> ServerEnvironment
    ServerEnvironment --> ServerActiveObjectMgr : m_ao_manager
    ActiveObjectMgrBase <|-- ServerActiveObjectMgr
    ActiveObjectMgrBase --> ServerActiveObject
    ServerActiveObject <|-- PlayerSAO
```
图中 ActiveObjectMgrBase、ServerActiveObjectMgr 是为免同名歧义使用的显示名，实际 C++ 类型分别为全局模板 `::ActiveObjectMgr<ServerActiveObject>` 和 `server::ActiveObjectMgr`。全局模板拥有 `ModifySafeMap<u16,std::unique_ptr<T>>`，服务器实体以 uint16 ID 索引；RemoteClient `std::set<u16>` 已知集合维护的是每客户网络可见身份，`m_known_by_count` 则累加多少客户知道该对象。
## 3. 设计流程：同一个对象半径决定进入和离开
```mermaid
flowchart TD
    A["每 server step：使 observer cache 失效"] --> B["合法 RemoteClient + PlayerSAO"]
    B --> C["配置 radius / player_radius / wanted range"]
    C --> D["遍历该 client known IDs 判 Remove"]
    C --> E["遍历所有 active objects 判 Add"]
    D --> F["不存在/isGone/超距离/不可观察：remove"]
    E --> G["存在且未gone/距离合格/可观察/此前未知：add"]
    F --> H["两个 vector 是否都空？"]
    G --> H
    H -->|是| Z["无需发送"]
    H -->|否| I["序列化 remove ID / 擦除 known / count--"]
    I --> J["序列化 add ID,type,初始化 / 插入 known / count++"]
    J --> K["Send()"]
```
半径从 `active_object_send_range_blocks × MAP_BLOCKSIZE` 得到；`my_radius=min(radius,wantedRange×MAP_BLOCKSIZE)`，如果 <=0 则回到 radius；另 `player_transfer_distance` 与旧兼容标志决定 player_radius，0代表玩家距离无限。环境函数把距离乘 BS 转换为内部单位，负 player_radius 归零。普通对象与玩家对象按**类型**分别用对应半径，非 Enter/Leave 双阈值。getRemoved 遍历 known：不存在、isGone 立即列入 gone=true，越界或不再允许观察 gone=false。getAdded 遍历所有 active：空指针/isGone 排除，再三维 Euclidean `getDistanceFrom` 判断，同阈值判 <=，player_radius=0 免距离限制、过滤有效观察人、去除已知对象。观察者策略由自身与附着父的 Observer 名称集合求交集；unmanaged 无限制，结果缓存，server step 使失效。无摄像机方位、远裁剪或 bounds 的判定。
示例普通对象，R=10，距离序列9,11,9,11,9,11,9，初始 unknown，逐次进/出7次；如果加外阈值12模型则只有初次进，Luanti 现行没有此机制。另 Player 对象设置 player_radius=0，距离100仍可加入（需符合观察者策略），不能把它误作普通对象的外半径。前面是数学推演不是运行测试。
```text
# 解读伪码、非原库源码
for id in known:
  if missing(id) or gone(id) or not range(id) or not allowed(id): remove.add(id)
for object in active_objects:
  if valid(object) and not gone(object) and range(object) and allowed(object):
    if id not in known: add.add(id)
if remove or add:
  update known; update object's known count; send delta
```
网络层：remove/add 用同一 packet；remove 只写 ID，删 known、count 在 >0 时递减；add 取 type 与 getClientInitializationData(protocolVersion)，known 插入并 count++。known 已在 Send 之前更新，不代表远端客户端已经实际收到；正常数据路由跳过 client unknown IDs（server.cpp L930–945），附着对象另有位置同步过滤。真正服务器对象释放与感兴趣范围离开分层：`removeRemovedObjects` 只在 isGone 且 known count=0 后完成删除/失活收尾，不能因某观察者离开就认定逻辑死亡。
## 4. 性能模型、适用范围和待验
设 N 活跃对象数、K 客户 known 数、A/R 新增/删除大小、C 观察者数。每客户 Add 全扫描 N，known std::set 查找 O(log K)（仅通过其他条件后的候选执行），Remove 遍历 K 并按 ID lookup；若映射查找复杂度与 observer 集合缓存成本另计，总体至少 O(C*N) 枚举；网络输出与实际 A+R 有关，遍历成本并不因无变化消失。known-set 更新是 O(log K)，内存除全体对象外与 sum K 相关；不要视为与 AOITest Linear 的同一个实现，容器、分支、距离、单位、同步及网络不同。没有真实 CPU/GC 的可比数据。
历史 `Reference/TestLuanti/README.md` V8 一维谓词7次翻转只是模型结果；本轮只是固定源码阅读，无原库运行/Unity适配。Project3D 可以借鉴逻辑对象 ID、单观察者 known set、取消/释放责任区分和增删差分，现有 AOITest Linear 在动场景胜出不代表 Luanti 更快。我们的客户端仍需渲染/资源预算、Enter/Leave 滞回、相机精判和每观察域独立状态，不把服务器授权范围和主相机范围等同。
## 5. 源码锚点
- [server.cpp L848–881](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/server.cpp#L848-L881) step 驱动；[L2244–2320](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/server.cpp#L2244-L2320) 半径和网络差分；[L930–966](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/server.cpp#L930-L966) 已知对象过滤。
- [serverenvironment.cpp L1226–1298](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/serverenvironment.cpp#L1226-L1298) 新增/移除；[L1484–1518](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/serverenvironment.cpp#L1484-L1518) gone 与计数。
- [server/activeobjectmgr.cpp L158–201](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/server/activeobjectmgr.cpp#L158-L201) 全扫描；[server/activeobjectmgr.h L16–42](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/server/activeobjectmgr.h#L16-L42) 派生类；[activeobjectmgr.h L15–71](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/activeobjectmgr.h#L15-L71) 全局模板与拥有容器。
- [server/clientiface.h L212–292](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/server/clientiface.h#L212-L292) RemoteClient；[serveractiveobject.h L212](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/server/serveractiveobject.h#L212) known-by count；[serveractiveobject.cpp L95–138](https://github.com/luanti-org/luanti/blob/36519992665afd7e4f25678a8406d16150e7870b/src/server/serveractiveobject.cpp#L95-L138) 观察者交集及缓存。
