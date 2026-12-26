# AOI 统一适配中间层
实现基线：AOITest-AI e406561。源码均为 Assets/AOITest/Core/ 下当前实现。AOITest的本地模拟不是服务端AOI授权；客户端逻辑实体数据与实际表现分离。
## 架构图
```mermaid
flowchart TD
 E[EntityCatalog 权威实体和身份] -->|BuildIndexBounds/active mask| S[SelectedAoi 适配中间层]
 E -->|Changed slot generation Bounds alive| S
 R[AoiRegistry 工厂目录] -->|独立候选实例| S
 S -->|Build/Update/Query| A[六种快照候选或第七快照适配]
 S -->|QueueUpsert/QueueRemove/FlushDirty| I[第七双层松散增量网格]
 A -->|查询槽号 ids| S
 S -->|marks + ZoneAt| Z[旧圆/九宫格分类]
 I -->|SelectedAoi.QueryBucketMembers| C[CameraBucketInterest 粗候选及精确可选]
 E -->|权威Bounds| C
 Z --> L[CapsuleLeases 表现租约]
 C -->|Desired 与 IsVisible| L
 L --> P[AoiPresentation GO/GPU/Pooled]
 C -->|renderZones 授权| P
```
## 类图
```mermaid
classDiagram
 class EntityData {
 +long EntityId
 +Vector3 Position
 +float Radius
 +float Height
 +Vector3 Center
 +Bounds Bounds
 }
 class EntityCatalog {
 -EntityData[] data
 -bool[] active
 -long nextEntityId
 +int AliveCount
 +long Revision
 +Changed(slot,generation,body,alive)
 +TryDespawn(int,long) bool
 +TryRespawn(int) bool
 +TrySetPosition(int,long,Vector3) bool
 +TrySetSize(int,long,float,float) bool
 +BuildIndexBounds() Bounds[]
 +BuildActiveMask() bool[]
 }
 class IAoiCandidate {
 <<interface>>
 +string Name
 +Build(Bounds[]) void
 +Query(Bounds,List~int~) void
 }
 class IAoiMovingCandidate {
 <<interface>>
 +Update(Bounds[]) void
 }
 class IActiveAoiCandidate {
 <<interface>>
 +Build(Bounds[],bool[]) void
 +Update(Bounds[],bool[]) void
 }
 class AoiRegistry {
 -Dictionary~Type,Func~ factories
 +Register(factory) void
 +Create() List~IAoiCandidate~
 +Create(float) List~IAoiCandidate~
 }
 class SelectedAoi {
 -List~IAoiCandidate~ options
 -List~int~ ids
 -bool[] built
 -int[] marks
 -Bounds[] bodies
 -bool[] active
 -int epoch
 -int index
 -IncrementalLooseGridCandidate eventCandidate
 +Select(int) bool
 +Update(Bounds[],bool[]) void
 +Query(Vector2) void
 +Zone(int,Vector2) int
 +ValidateQuery() bool
 +FlushEvents() bool
 +DetachEvents() void
 +QueryBucketMembers(Bounds,List~int~) void
 }
 class IncrementalLooseGridCandidate {
 +QueueUpsert(int,long,Bounds) bool
 +QueueRemove(int,long) bool
 +FlushDirty() void
 +QueryBucketMembers(Bounds,List~int~) void
 }
 class CameraBucketInterest {
 +Evaluate(Camera,SelectedAoi,float,int) void
 +RefreshExact(Camera) void
 +IsVisible(int,bool) bool
 +Prewarm(int,int) int
 }
 class CapsuleLeases {
 +MoveInterest(CameraBucketInterest,EntityCatalog,float,float,int) bool
 +Slot(int) int
 }
 class AoiDemo
 class AoiPresentation
 EntityCatalog *-- EntityData : owns array
 IAoiMovingCandidate --|> IAoiCandidate
 IActiveAoiCandidate --|> IAoiMovingCandidate
 IncrementalLooseGridCandidate ..|> IActiveAoiCandidate
 AoiRegistry ..> IAoiCandidate : creates
 SelectedAoi *-- IAoiCandidate : options
 SelectedAoi --> EntityCatalog : references
 SelectedAoi --> IncrementalLooseGridCandidate : event alias
 CameraBucketInterest --> EntityCatalog
 CameraBucketInterest ..> SelectedAoi
 CapsuleLeases ..> CameraBucketInterest
 AoiDemo *-- EntityCatalog
 AoiDemo *-- SelectedAoi
 AoiDemo *-- CameraBucketInterest
 AoiDemo *-- CapsuleLeases
 AoiDemo *-- AoiPresentation
 AoiPresentation ..> CapsuleLeases
```
## 1. 权威目录与身份
EntityData.cs:50–72,93–246。EntityData是immutable readonly struct，Bounds中心=Position+up×Height/2、尺寸=(2Radius,Height,2Radius)，Position为地面根；真实尺寸变化不能只更新Transform。EntityCatalog唯一持有data/active密集数组及AliveCount，slot是数组下标可以重用，EntityId是本次生命递增long（每world重新建立）。死亡/移动/resize校验slot、alive、expectedEntityId，复活分配checked增长新ID且回到原格；输入非有限或非法尺寸拒绝，值相同的操作不递增Revision。实际更新成功后先写权威状态、Revision++再同步通知Changed(slot,id,body,alive)。空间索引镜像而非实体所有者。
BuildIndexBounds新建密集数组包含所有槽；活跃mask独立，BuildActiveMask clone、CopyActiveMask复制到复用数组。不要用候选槽号直接判定新旧生命，也不要把Revision当generation。AoiDemo.Target来自ObserverData玩家XZ，摄像机不是服务器AOI。
## 2. 候选接口与注册
AoiRegistry.cs:7–62、IAoiMovingCandidate.cs:5–11、IActiveAoiCandidate.cs:5–13。基础IAoiCandidate暴露Name/Build(Bounds[])/Query(Bounds,List<int>)。调用方可复用结果列表，适配器清空再填充，不返回GameObject或资源；数组顺序固定。注释称保守候选，但现有 ValidateQuery 要求真实XYZ AABB相交的槽集合精确相等（无重复、无假阳性/漏项）。IAoiMovingCandidate追加同长度稳定快照Update；若仅实现基础接口，SelectedAoi.Update退化全量Build。IActiveAoiCandidate追加Build/Update带bool[] active，false槽不得返回；null等于全活动。支持随机死亡必须实现活动接口或在外层补足契约；当前旧六均适配，不能将仅基础接口的新算法直接算入死亡比较。
AoiRegistry.Register按factory().GetType()去重、工厂需每次返回新实例；Create()先Linear、FixedXZ，再按Name ordinal排序四Vendor适配（Horizon/Mirror/NetOctree/UnityOctree），保持六个旧入口；Create(float)将第七增量网格追加末尾，Inspector/老测试固定索引边界需随新增算法评估。SelectedAoi拥有每world这一份options，而非每帧执行所有算法。第三方原库不修改，adapter转换数据与查询输出。
## 3. SelectedAoi 运行契约
SelectedAoi.cs:12–48 字段：options候选实例列表，index当前编号；built[i]表示相同最新快照是否已Build，未更新者失效；bodies是按slot排列的空间快照（事件模式OnEntityChanged同步改镜像），active是快照活mask；ids是传统Query返回槽集合；marks[slot]为命中查询批次代号，epoch是当前批次而非生命代次，轮次溢出先清marks再递增；queryVolume保存最近一次传统查询区域供ValidateQuery。首次构造分配列表/标记一次，选定初始算法。
- Select:71–141：非法编号返回false；先Flush并解除旧事件订阅，构建活mask、全部缓存失效；进入第七真实事件模式时ResetEvents，全部存活实体按真实Bounds/EntityId初始登记，更新历史保守MinEventY/MaxEventY，Flush后订阅Changed；旧快照算法仅在built=false时Build。
- DetachEvents:144–152解绑并清死亡跟踪；AoiDemo.RebuildWorldCore及OnDestroy调用，不保留旧world订阅。
- OnEntityChanged:171–187更新bodies[slot]；活体QueueUpsert，死体QueueRemove，选配死槽历史地图清理；高度带只向外扩张，不漏高Boss。
- FlushEvents:190–202返回是否有pending并累加index时间，无事件不扫描全部。
- Update:205–234若处事件模式抛异常避免混合口径，否则按IActive/IAoiMoving/基础Build选择、保存快照引用、标其余built=false。
- Query:236–262按UsesGrid或圆心构建Inner+Buffer包围盒，调用当前Query填ids，再给返回槽marks=epoch；ValidateQuery:267–285逐槽用独立真实Bounds.Intersects和alive判断，检查集合与数量（重复会失败）。
- Zone:287–316死或未命中直接Outside=0；读权威Position XZ，旧圆按平方距离，旧九宫格按相对吸附网格中心的Chebyshev距离，<=Inner为2、<=Inner+Buffer为1，剩余0。UsesGrid是算法名包含fixed-grid/Grid2D/WorldGrid的旧显示策略，非索引算法本身；GridCenter uses double Inner×2/3及floor，不等固定网格的Cell=8，也不是新相机粗格。QueryBatch标记避免每帧清全表，前提先Query再Zone。传统Query返回的是候选集，不能直接视为Inside。
## 4. 流程图
```mermaid
flowchart TD
 A[AoiDemo世界更新 EntityMotion/Lifecycle] --> B{事件模式}
 B -->|否| C[权威Bounds与mask稳定快照]
 C --> D[SelectedAoi.Update 当前算法]
 B -->|是| E[Changed QueueUpsert/Remove]
 E --> F[FlushDirty 发布动作]
 D --> G{实际展示模式}
 F --> G
 G -->|旧圆/九宫格| H[Query + marks/epoch]
 H --> I[ZoneAt + 活跃租约]
 G -->|第七相机模式| J[投影八角高度带 + 双量化候选]
 J --> K[Inside/Preview/Outside + Desired容量]
 K --> L[MoveInterest/预取预算]
 K --> M{精确开关}
 M -->|是| N[RefreshExact真实3D Bounds/Planes]
 M -->|否| O[Inside授权]
 I --> P[Publish显隐/回收]
 L --> P
 N --> P
 O --> P
```
## 5. 第七索引与表现界限（已有能力）
IncrementalLooseGridCandidate.cs:112–149,151–244,281–422,441–607,609–end：直接接口QueueUpsert(slot,generation,Bounds)/QueueRemove(slot,generation)/FlushDirty以字典pending覆盖同槽最终合法事件，dirty去重同帧，已死亡generation墓碑拒绝同/旧代，复活新代；Fat留有余量，实际Body仍更新，必要越界/换代/真实缩小触发降层才重登记；Fine/Coarse/Large单层、格集合反向位置、交换尾O(1)撤挂；实际精确Query按Body XYZ交集，格去重stamp；独立QueryBucketMembers只比较量化覆盖格（Large虚拟粗格/巨大范围安全回退），不按Body过滤。第七也实现旧快照接口供旧口径基准（涉及逐槽扫描，不能称直接事件增量）。SelectedAoi.QueryBucketMembers:55只允许eventCandidate存在时调用，上层CameraBucketMode限定。
CameraBucketInterest.cs:80–253,260–end：camera.ViewportToWorldPoint近远八角+12边裁剪到保守高度带，XZ扩小裕量；Evaluate每次查Inside、扩大buffer查Preview并排除Inside重复，priorIds清离开，按真实Bounds到相机距离+slot超容量排序得到Desired，预览仅预算缓存标记无资源实例。精确可选RefreshExact对Inside真实3D Bounds与六面相交，默认粗mode零平面；精确仅缩小显示授权，不改变三态、Desired、预取、租约、身份。
AoiDemo:333–387重建权威与索引/表现，426–480切换安全准备新表现并替换旧，事件与快照路径分别发布，传统Evaluate约775–850，PublishWorld852–869，OnDestroy871–895解绑和释放。相机模式CapsuleLeases.MoveInterest:249–end按Desired/当前身份管理容量、创建预算、离开保持时限与压力回收；Outside立即隐藏，保留租约不等于Inside；预取是模拟元数据。AoiPresentation只管GO/GPU/Pooled表现，slot texture w授权与真实生命ID区别。项目已有的CameraBucketInterest.Evaluate仍是每次重跑两次bucket查询，不是跨帧observer增量；当前仅一个演示observer，真实多observer lease共享/关闭未完成。
## 6. 接入新算法（最小代码示意，非已新增生产代码）
仿 Assets/AOITest/TestMirror/MirrorGridCandidate.cs:9–29，使用 RuntimeInitializeOnLoadMethod(BeforeSceneLoad) 注册factory；示意一个明确支持每次重建的基准：
```csharp
using System.Collections.Generic;
using UnityEngine;
namespace AOITest
{
    /// <summary>仅演示最小接口的包围盒快照扫描。</summary>
    public sealed class ExampleCandidate : IAoiCandidate
    {
        private Bounds[] bodies;
        public string Name => "Example bounds scan";
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
            AoiRegistry.Register(() => new ExampleCandidate());
        }
        public void Build(Bounds[] input)
        {
            bodies = input;
        }
        public void Query(Bounds volume, List<int> results)
        {
            results.Clear();
            for (int slot = 0; slot < bodies.Length; slot++)
            {
                if (bodies[slot].Intersects(volume))
                {
                    results.Add(slot);
                }
            }
        }
    }
}
```
该例仅静态全活；需要随机死亡必须实现 IActiveAoiCandidate 并排除false槽，运动需 IAoiMovingCandidate（或Build退化）；负坐标/边界、大Bounds、重复、非法输入、重生、切算法与索引失效、独立逐帧全量真值均需验证。更新UI范围/测试Count和既有六/七算法兼容前不能直接提交示例；性能公平按同输入轨迹/seed/活动比例/实际Update+Query+Mark+Classify阶段/E2E分位数及极值，旧快照与direct event统计不可混用，GC无法校准标NA，真实Unity后端待实测。具体各库机制见后续20篇报告。
## 7. 版本004跨帧观察状态（新方案，尚未接入基线）
新增 AoiMembershipJournal/ObserverCellKey(layer,x,z)/ObserverEntityKey(slot,generation)、每观察者 AoiObserverHistory。WorldGrid封存版本化FrameDelta（桶增删、BodyDirty、LargeDirty），观察者维护上一帧Inside和Outer格集合+独立两计数；old-only扣旧桶成员、new-only加发布后新桶成员、交集应用delta；无old快照时按当前桶减并逆修正同帧delta，身份为slot+generation，先合并净变化再发布一次ZoneChanges/VisibilityChanges，跨格或跨层净0不闪烁/重租。Outer包含Inside，Outside=两者计数皆0；Large虚拟粗格独立集合差分。不同observer不共享可见状态，关闭仅释放自身租约/引用。平面改变重判当前Inside（yaw/FOV同格也有效），否则只判BodyDirty/新进入，粗模式完全不精筛。首帧/漏帧从当前桶全量重建。独立组件云端验证与真实Unity接入必须区分；具体设计参见下一章。
