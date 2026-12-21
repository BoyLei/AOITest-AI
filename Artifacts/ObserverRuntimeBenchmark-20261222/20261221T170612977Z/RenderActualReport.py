import csv,pathlib,sys,collections
p=pathlib.Path(sys.argv[1]); raw=list(csv.DictReader((p/'Samples.csv').open()))
data={(int(r['scenario']),int(r['precise']),r['implementation'],r['metric']):r for r in csv.DictReader((p/'MetricSummary.csv').open()) if r['repeat']=='all'}
names=['静止稳态','轻移10%','满移100%','反复跨格/尺寸','死亡重生','Yaw','平移/回返','远端预览开闭']
lines=['# 003 vs 004.2：真实Mac Unity AOI运行时对照报告',
'2026-12-22 01:15 SGT，狗子。Run ID 20261221T170612977Z。Unity 2022.3.62f3c1 / Metal，Mac M1 Pro；实际PlayMode，现有唯一AOITest Editor。96/96组，11,520测量样本，5,760严格配对；真实专项40,082+2,828断言旧回归，新6,757断言，全部PASS。结束正常恢复EditMode，无重启。',
'## 结论',
'004.2适合轻/中度运动、边界与部分死亡重生，但不是所有情况普遍更快。真实003本就会跳过静止无变更的观察和资源层，不能用云端强制全扫数据夸大改进。静止004.2仅有0.007–0.014ms绝对额外开销（版本维护）；远端预览开闭相对百分比回退大、绝对平均增加约0.07ms，尖峰需留意。100%移动精确模式仍退化；真实新专项没有发现显示或租约正确性问题。建议保留可选开关，待生产相机/预览综合负载验证后再定默认。用户未验收。',
'## 方法和边界',
'真实EntityCatalog 17,689槽、200×200m、1.5m间距、同一权威初始随机半径、固定seed72943/73044/73145、每组48帧预填租约+20预热+120样本；实际Camera俯视40度、高20m、60度FOV、16:9，固定逻辑时刻1/30s、同轨迹，AB/BA交错重复3轮。真实SelectedAoi双层松散网格8/32m及原003查询或004.2 Begin/Seal+EvaluateIncremental；004粗不开BodyDirty、精开启；资源层实际MoveInterest租约4096上限、128创建/每逻辑帧、预取32/cache256、外留存2s，GameObject默认后端实际ApplyLeases/PublishCameraBuckets。两独立实际相机观察，远端预览仅观察资格，不配置真实共享资源租约或画中画渲染；主呈现租约独立验证。',
'Core=相机姿态+真实权威事件/queue/flush/journal+观察粗/精；E2E=Core+主租约和GO表现发布。非完整游戏帧，无Camera.Render/GPU耗时，无网络/UI/真实PlayerProfiler；旧003无变化按实际门槛跳过（resource_dispatch、observer_evaluated独立记录），004每帧推进已封存版本，无变化同样跳过资源层。全量独立QueryBucketMembers和GeometryUtility真值、CSV写入都在计时外。授权不是实际像素；lease允许合法分配次序不同，逐帧严格比区域/精确资格/权威代次hash等，不要求物理slot微观顺序。',
'GC：线程分配校准失败，所有gc_thread_bytes=NA；Unity当前Mono无GetTotalPauseDuration，暂停NA；仅Gen0 CollectionCount可用，Gen1/2=NA。本组全部计时窗Gen0总4（003一、004.2三），不是单独算法暂停时长，不能归因GC。对照云托管GC诊断另列，不混为真实Unity。',
'## 三重复聚合结果（毫秒）',
'| 场景 | 粗精 | Core 003→004.2 | Core减少% | E2E 003→004.2 | E2E减少% | E2E P95 003→004.2 | P95减少% | E2E P99 003→004.2 | P99减少% |',
'|---|---|---:|---:|---:|---:|---:|---:|---:|---:|']
def v(s,pr,impl,m,k='mean'):return float(data[s,pr,impl,m][k])
def pair(s,pr,m,k='mean'):
 a,b=v(s,pr,'003',m,k),v(s,pr,'0042',m,k)
 return f'{a:.3f}→{b:.3f}',f'{100*(a-b)/a:+.2f}%' if a else 'NA'
for scenario in range(1,9):
 for precise in (0,1):
  cells=[names[scenario-1],['粗','精'][precise]]
  for metric,k in [('core_wall_ms','mean'),('e2e_wall_ms','mean'),('e2e_wall_ms','P95'),('e2e_wall_ms','P99')]:cells+=list(pair(scenario,precise,metric,k))
  lines.append('| '+' | '.join(cells)+' |')
lines += ['','百分比=(003-004.2)/003×100，正为减少，负为回退。近零基线优先看绝对差。120样本每复测P99近极端，保留全部三个重复，聚合360仅用于总览。','## 真实访问量、资源执行与预算','| 场景 | 粗精 | 003→004.2观察执行比例 | 003→004.2资源执行比例 | 004.2桶扫描/成员访问/保留差量 | 精确测试003→004.2 | 实际主租约均值003→004.2 |','|---|---|---:|---:|---:|---:|---:|']
for s in range(1,9):
 for pr in (0,1):
  row=[names[s-1],['粗','精'][pr]]
  for m in ('observer_evaluated','resource_dispatch'):
   row.append(f'{100*v(s,pr,"003",m):.1f}%→{100*v(s,pr,"0042",m):.1f}%')
  row.append('/'.join(f'{v(s,pr,"0042",m):.1f}' for m in ('bucket_scans','bucket_member_visits','retained_delta_visits')))
  for m in ('exact_tests','leases'):
   row.append(f'{v(s,pr,"003",m):.1f}→{v(s,pr,"0042",m):.1f}')
  lines.append('| '+' | '.join(row)+' |')
lines += ['','003未暴露桶成员扫描计数，NA；004.2静止稳态每帧bucket/member/exact均0。所有帧预算、授权、alive，旧代和复活True state验证通过；两个观察者状态哈希及trace严格匹配。实际配对中Desired、lease数量、authorized、pending、retained、rents、returns和resource_dispatch也逐帧相同；有78对prefetched缓存计数不同（仍各自未超256上限），因此不能声称全部资源元数据完全相同。租约物理顺序不是比较的核心真值。']
c=collections.Counter((r['scenario'],r['precise'],r['implementation']) for r in raw if r['gc_collections_gen0']!='NA' and int(r['gc_collections_gen0']))
lines+=['','## 真实GC记录','| 场景 | 模式 | 实现 | 非零Gen0计数帧 |','|---|---|---|---:|']
for (s,pr,impl),n in c.items():lines.append(f'| {names[int(s)-1]} | {["粗","精"][int(pr)]} | {impl} | {n} |')
lines+=['','因分配与暂停无法校准，不能宣称此Mac上 allocation=0 或GC耗时=0。','## 复现与证据','[样本](Samples.csv)、[完整逐轮/聚合统计、最高最低5](MetricSummary.csv)、[改善率](Improvement.csv)、[实际摘要](ActualSummary.txt)、[运行条件](Metadata.txt)、[状态](Status.txt)、[套件恢复](SuiteStatus.txt)、[旧相机回归](UnityCameraBucketRegression.txt)、[新Runtime专项](UnityObserverRuntimeRegression.txt)、[刷新](RefreshStatus.txt)、[源版本SHA](MeasuredSource-SHA256.txt)、[证据SHA](Evidence-SHA256.txt)。后台测试最初疑似停帧，保留BackgroundStall原RUNNING证据，后来同一run自然继续直至最终PASS；不再将中间等待误记为失败。实际Editor保留。']
(p/'ActualPerformanceReport.md').write_text('\n'.join(lines)+'\n')

