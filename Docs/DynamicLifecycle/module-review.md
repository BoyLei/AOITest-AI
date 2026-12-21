# 阿福｜AOITest 生命周期独立验收清单（准备稿）
当前基线 879f3fd；先读静态代码，运行等负责人通知，不并发启动 Unity。下列是**待执行验收**，不是通过结果。

## 基线缺口
- EntityCatalog 固定密集数组，ID=索引+1，仅 SetPosition，EntityMotion.Advance 遍历固定 N；旧 benchmark 测的是持续在出生格内往返，旧 oracle 每条 Bounds 都参与，不能证明删除/新增/重用。
- CapsuleLeases.Move 使用初始规则格与 observer center 的差分；observer 静止直接 return。MoveDynamic 遍历所有实体并租赁在创建半径内的对象，不区分存活。必须独立于运动开关推进死亡/复活与实际位置更新。
- AoiDemo.AdvanceMotion/Evaluate 由 motion!=null/observer变化/MeasureEvery 触发，死亡/复活即使 motion关闭仍须更新快照、候选、租赁、颜色与计数。
- 两个 shader 按 slot.xy/TextureExtent 取 stateTexture；旧 EntityMotion 0.45格内往返才保证实体ID与格对应。重生跨格或自由运动必须用稳定实体索引/slot状态，不能读取位置所属的另一实体颜色；minimap 同样不能按出生索引显示。
- GameObject ApplyLeases 先归还再绑定，然后 Trim 未再次绑定的对象（不是永久保留对象）；GPU slot.w=0 与 Pooled Mesh sentinel 必须确保死亡不可见，showBlack 为 true 也不能绘制死亡实体。renderer/algorithm 切换必须重新同步最新身份状态。
- 固定租约容量由均匀栅格密度推导。若重生自由聚集，须有确定的容量约束、动态扩容或明确重生规则；不得吞掉可见实体或因容量超异常。
- 旧历史 5400帧、参数23/23、生命周期非测试数据，不得直接拿来作为本轮通过。

## 验收矩阵（按已读模块方案校准）
| ID | 场景 | 独立期望/证据 |
|---|---|---|
| AF-01 | 初始关闭生命周期，移动关闭；固定 seed | 原始逻辑数量与旧六算法结果一致，死亡/重生为0；旧功能没有回归 |
| AF-02 | Inspector 死亡率 0 → 非0 → 高危险率 → 0；观察者静止、移动关闭 | 参数即时读入；可核确定性死亡事件，死亡率0无新增事件；非0生效且未重建整世界；需记录概率定义（每实体每秒危险率 λ：每帧概率=1-exp(-λ×dt)，不是100%立即死亡）；边界 clamp |
| AF-03 | 使用高危险率、固定 seed 验证死亡且重生延迟>0 | 当前逻辑 alive 数降低、真正候选索引无该ID；查询/租约/状态/镜头计数均无已死ID；不能用远坐标伪装注销 |
| AF-04 | 复活延迟范围 min=max、min/max逆序、0，运行中改变 | 实时参数采用明确约定；在每槽原出生格重生，未要求随机全地图出生；无非法NaN/越界；已排定重生与新配置契约一致 |
| AF-05 | 同一槽真死再生，正落AOI内；另选一只颜色不同实体 | 逻辑身份规则明确（新ID或代际），旧引用不影响新对象；slot复用一致，按真实Pos/Bounds判；新半径/颜色正确，旧格不残留 |
| AF-06 | 强制死在Inside/Preview/Outside（ShowBlack 开/闭）；三后端各自验证 | 死亡帧：GO unbind/component disable且下一帧无残留；GPU/mesh slot sentinel disabled；重生后只在合法租约生效，颜色匹配所属实体；支持性不足记BLOCKED非PASS |
| AF-07 | 死亡同帧释放、另一实体租用同slot；同ID重生（如允许） | 租约唯一映射，全局 free+active=capacity；release先于bind，无重复放还、stale bound/mesh/颜色；切换渲染器后仍正确 |
| AF-08 | 6个候选算法同seed同固定步长场景，真实增删+移动 | 独立 oracle 按alive及真实Bounds比较完整候选ID，其后校验zone和leases：无漏/重复/死ID；单一 snapshot 不构造 oracle 自证 |
| AF-09 | 固定种子相同操作重复两轮，改变seed第三轮 | 死亡/重生ID、事件tick、坐标和计数可复现；不同seed至少有差异；时间单位明确，FPS不同不误报；不得依赖 UnityEngine.Random 全局状态 |
| AF-10 | 运行跨 AOI 主区/缓冲区/创建半径的 probe，观察者静止及移动/远近回跳 | 区域实际改变且次数>0，移动实体真跨 AOI 边界（不要求跨出生格）；每帧状态参考独立几何 oracle；现有三态几何带不等于滞回，不把需求扩成生产滞回 |
| AF-11 | 多轮 churn，切换算法/渲染器、关闭生命周期、修改重生范围 | 无 stale index/cache、租约超限；活跃、待重生与总容量关系符合模型；无 console exception，内存/对象数不随总死亡次数无界增长 |
| AF-12 | 旧 0/10/100% benchmark 与新 churn 数据分别保留 | 旧 benchmark 显式禁用 churn 并恢复旧配置；新输出单独目录/参数/seed/每帧实际生灭统计，计时将 index 操作与表现分开；结束状态仅在全部验证完成后 PASS |

## 证据保存
每个实际测试记录 Unity版本、HEAD/dirty文件、场景、seed、固定dt或实际时间、参数、算法、后端、oracle对照及失败ID；可用截图说明画面，但不代替数据。不能静默覆盖历史结果。GPU不支持需标记未实测。核查项目进度表后再交。

## 实现初段静态核对（尚未整合）
EntityCatalog.TryRespawn 明确同槽出生格还原、生成新的单调 long ID，TryDespawn 检查旧 ID；EntityLifecycle.Advance 独立 Random、按 λ/dt 计算概率、预设每死亡时的独立 respawnAt、恢复先于下次死亡。现阶段未见所有调用方。风险：修改 seed 若直接构造新 lifecycle 对象会丢失旧 respawnAt 与计数，必须保留 timer 或明确仅下次重建生效，不能以换 seed 无条件即刻复活既有亡者；参数 min/max 更改应用下一次死亡还是已有排程要明确定义。彪子已确认原 shader/minimap格映射在同槽出生格+运动<=0.45格内成立，若未来放开跨出生格则须修；本轮无需强制重构。Vision在生命周期模式独立关闭，不能将之算作验证通过。

## 冻结实现静态复查
- AoiDemo.AdvanceLifecycleAndMotion 首次创建 mask，初始化强制更新；changed 写 dirty，即使 observer 不动且 moveEntities=false 也重新 Evaluate；关闭开关时 LifecyclePending 仍推进剩余重生，最后恢复普通路径。每帧 ClearIndexUpdateTiming，Live 数据和 CPU 总耗时无条件纳入增删成本，修复最初发现的计时遗漏。
- Six adapters：Linear 加入 dense activeSlots / activeIndices 交换删除；Grid/Horizon 依据新旧活性及占格差分删除/插入；Mirror 原生无逐条 Remove，成员变化触发批量清空/重填；两个 Octree 真 Remove/Add 且 Count 对活体数量校验，并保守地退化线性。SelectedAoi 复用 alive snapshot，算法切换 build 当前 mask。以上静态核对通过，不代表所有原库运行状态。
- CapsuleLeases.MoveDynamic 同时校验 alive、leasedEntityIds、实际位置；释放先于重新取得。ApplyLeases 清已释放 slotPixels，再给 acquired slot 填最新位置和半径；Evaluate 清旧 zone=-1 再分类。GameObject 对象归还先 disable，随后 trim，或同帧复用。
- Inspector 的 lifecycleSeed 参与 RebuildWorld 条件，意味着修改种子会重整世界、计数清零；其他 death hazard 与重生延时参数逐帧读取，已排队 respawnAt 不追溯修改。建议明确在 UI 说明 seed 更改是重置，不是热替换随机流。
- Vision 生命周期启用或等待死者恢复时禁用，停用且全活可用户重开重新采样；历史 Vision moving sphere 没有每帧同步仍保持原风险，本模块不声称修复。
- AoiLifecycleRegression.cs 检查真实 GameObject bind、死亡/新ID、重复/过期命令、六算法候选/区域/租约；直接反射组件非 AoiDemo 实际入口，强制移动测试也非真实 EntityMotion 连续跨界；待狗子实测后按覆盖程度打结论。旧 shader 透过 slot.w 与 state 排除死亡，但仅静态成立，实际 GPU/Pooled 像素、平台支持、切换后恢复需分别检查。
- 新独立脚本 audit_lifecycle_benchmark.py 已使用合成 CSV（4320样本、36组、2生灭事件）通过正例，并拒绝 RUNNING 不完整状态；未读取尚未生成的真实新数据。

## 23:13 实测回执独立验收（阿福）
本次核的是狗子已经在 Unity 实际执行的结果和真实测试脚本；没有另开 Unity 或独立重跑。原始证据：
- `Artifacts/EntityLifecycleRegression-20261221/LifecycleRegression.txt`：SHA256 6aca28db3d33944fa42fdb6dba3015aed8055a8c5e63972af23edecd0044718d，报告 UTC 15:13:18.3555360Z，23:13:23 文件修改时间；Unity 2022.3.62f3c1/Metal。
- `Assets/Editor/AOITest/AoiLifecycleRegression.cs`：SHA256 deabe8103397c3225f0bf557fa2dcc054c89c882352b64bc7b36882961212e48；UnityRecovery.log 169–230有编译/导入记录，421–467实际进入 PlayMode。并非仅静态编译或伪造数据。
- 独立解析文本：6个独立算法均标记 PASS，每组 93 帧（6定向+80随机+7排空），合计558 oracle帧；每组6041随机死亡及6041重生，合计36,246死亡及同数重生，注意是同一固定随机序列重复六次，不是六份独立样本。全部 digest 078DDF3F9941842D，seed=176381、dt=.1s、40m/2m=400逻辑槽，hazard=12/s、delay=.2–.5s；这是压力用组件直调，不等同 Inspector 最大 .5/s。
- 真实断言：独立真值逐ID核对 alive+Bounds.Intersects、实际几何区分类、租约集合/唯一槽与租还数量；位置、activeSelf、Renderer.enabled、实际 GameObject 绑定检查；掩码复制不别名、死者拒绝位置更新、同槽新ID、原点恢复、旧ID/重复命令拒绝、同帧复活租借、全部真注销/再生、关闭死亡继续排空、固定序列跨算法一致。边界测试直接设置点到 inner、outer、outer±epsilon 并移动观察者；不是连续随机移动实测。
- 结论：**作为第二独立证据验收，逻辑生命周期/六适配器候选/圆形区分类/租约/GameObject 绑定范围通过。** 不等同三渲染器/所有交互全部通过。
- 未覆盖：AoiDemo 实际 Inspector/UI live path、速度或seed改值的入口、不同seed差异、实时调重生延时、算法与 renderer 热切换、GPU间接与 pooled mesh实际绘制/像素、slotTexture/stateTexture读回、minimap颜色、九宫格自身几何（测试 ForceCircle=true）、真实 EntityMotion 连续跨界统计。测试不读像素、不实际启用相机，视觉效果不作PASS。保持待验证。
- 生命周期 benchmark 尚未生成 Status/Samples/Events；不发布新排名或时间统计，要等真实文件后使用独立审计脚本。

## 23:36 完整生命周期性能证据独立审计（阿福）
- 确实只读取完成的 run `20261221T151708961Z`，不混用 Interrupted 或前次35/36数据。Status.txt 精确 PASS 36/36，样本4320（36×120），事件25375（14483死亡/10892重生，含30预热；正式帧11178/10608），活体范围13969–14583。原始哈希：Status 65958a8a1c82bcff626748d4717883c82e969eb97118f3f97ecf3d3b5a2fc851；Samples 5236ad9ba6b78974fe9b18218b433882d6889a768a6a162def24134b86e44f31；Events 54e86e43031082680a401442ed26737c10a91befe1632ba7e66014819ecea358；Summary 799800f85cedefef885b2c6c826b0acfa2269da302b3872df10fd50474cca2f2。
- `python3 Docs/DynamicLifecycle/audit_lifecycle_benchmark.py Artifacts/LifecycleAoiBenchmark-20261221` exit0，完整实际输出 Audit-Afu-20261221T151708961Z.txt。独立逐slot重放代际变化/FNV hash，逐帧核对活体/死亡/复活、六算法相同场景的候选/三态/租还统计，核对36×120分组、无重复tick、run id一致、Core和分阶段加总正确，所有原报告 oracle 字段为PASS。
- 额外独立逐行核对 Summary 全部828条（36组×23指标）：样本数量、mean、min/max、P50/P95/P99 nearest rank、top5/bottom5数值及frame索引、NA/rejected均与原始CSV一致。
- 旧批量路径三档Core最快均为Linear，本run 0% 1.568/P95 2.836/P99 4.600ms；10% 6.835/11.393/14.961ms；100% 6.974/10.922/17.310ms。分阶段诊断不是生产一次更新时间，不能混同batch。所有GC_thread_bytes 4320条为NA，校准失败，不能说零分配。
- 范围：Unity2022.3.62f3c1，Apple M1 Pro Editor，无表现、17,689逻辑槽、seed20261221、dt≈1/30秒、危险率0.2/s、延时0.5–2秒。性能是本运行条件的观察，不与旧无churn/有表现 benchmark 直接同比。证据复核不是另开Unity重跑，候选ID oracle 是源码/日志检查，本脚本复算的是候选**计数**、事件/身份/统计，不宣称重建每帧候选ID。当前新双层网格尚无性能数据。
