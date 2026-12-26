# -*- coding: utf-8 -*-
import csv,pathlib,sys,collections
p=pathlib.Path(sys.argv[1]);summary=list(csv.DictReader((p/'MetricSummary.csv').open()))
route_names={int(r['route']):r['algorithm'] for r in summary}
data={(int(r['scenario']),int(r['route']),r['metric']):r for r in summary if r['repeat']=='all'}
names=['静止稳态','轻移10%','满移100%','反复跨格及尺寸','随机死生与旧代','Yaw旋转','平移回返']
lines=['# AOITest八路线同输入统一精确三态实机比较（003 / 004.2 / 六个现有适配器）',
'真实Mac Unity2022.3.62f3c1 / Metal，EditMode实际Camera、Bounds、GeometryUtility和各适配器源码，168组×120测量样本=20,160原始样本，三重复轮换，2,520同tick八路线严格配对。不是合成Unity类型；不是Player GPU/租约/表现完整E2E，真实003/004.2资源层专项另有PlayMode报告。所有算法沿用项目内现有C#适配器，尤其Horizon标明adapter only，不把服务器整库或API-only研究库假称已实测。',
'## 统一规则',
'每路线实际17,689逻辑槽、200×200m、1.5m间距、EntityCatalog同初始随机大小；输入同轨迹、固定seed72943/73044/73145，20预热+120采样/组，8路线顺序每轮轮转。包含静止、10%/100%移动、边界跨格和尺寸变换、死亡/重生旧代、Yaw、平移返还。实际Camera俯视40度、高20m、FOV60、16:9；同权威高度带投影视锥XZ包络，外扩2m。六旧库用实际双缓冲快照+active mask并计完整复制及索引更新；003/004.2用实际权威事件队列、Flush/Journal和生产相机策略。旧路径无变化跳过重算，004.2仍推进观察历史。这里统一规范化输出：真实Body与内包络相交且GeometryUtility视锥通过=Inside；否则真实Body与外扩包络相交=Preview；其余Outside。粗格候选可能不同，但三态必须完全相同；相同的空间结果语义使八类候选算法可横向比较。生产粗格语义、租约预算及真实发布另见003/004.2专项报告。没有强行为其它算法新增能力。',
'每样本真实权威目录变更+快照/事件索引为event_index_ms，实际相机/观察及统一精确三态归一为observer_canonicalize_ms；E2E为二者真实墙钟加总/直接计时；独立全量权威Body真值、CSV写入不在计时。原始样本中的候选数可以不同，其差异属于算法特征，所有真实三态和状态变更数、trace hash必须相同。GC线程字节校准状态见Metadata，缺失NA，不能说0。既有历史001/002/003报告口径不同，不直接计算改善。',
'## 三重复聚合E2E排序（毫秒）']
def v(s,r,m,k='mean'):
 return float(data[s,r,m][k])
for sc in range(1,8):
 lines += ['',f'### {names[sc-1]}','| 排名 | 路线 | E2E均值 | P95 | P99 | index均值 | observer/归一均值 | 候选数均值 | 004.2相对此路线耗时减少% |','|---:|---|---:|---:|---:|---:|---:|---:|---:|']
 new=v(sc,7,'e2e_ms')
 for rank,route in enumerate(sorted(range(8),key=lambda n:v(sc,n,'e2e_ms')),1):
  old=v(sc,route,'e2e_ms');pct=100*(old-new)/old if old else 0
  vals=[str(rank),route_names[route],*[f'{v(sc,route,m,k):.3f}' for m,k in [('e2e_ms','mean'),('e2e_ms','P95'),('e2e_ms','P99'),('event_index_ms','mean'),('observer_canonicalize_ms','mean')]],f'{v(sc,route,"candidates"):.1f}',f'{pct:+.2f}%']
  lines.append('| '+' | '.join(vals)+' |')
lines+=['','## 如何解读','同一个新04.2在不同负载的排序可能变化；静止原003跳过重算本来就很轻。Linear是低结构复杂度基线，不能因不适配生产AOI的语义就移除或假定慢，高移动场景维护大型索引的成本可能超查询收益。每帧分配、P95/P99及范围应与均值共同决策；单机Editor测量可能有background负载变化，三个轮次分别保存，不当移动端终态性能/全游戏性能。提高或降低以各路线同期E2E为分母，正=004.2耗时减少；负=回退。','## 全部证据','[原始样本](Samples.csv)、[全部指标/逐轮/聚合/高低5](MetricSummary.csv)、[同条件名次与改善率](Rankings.csv)、[摘要](ActualSummary.txt)、[运行条件](Metadata.txt)、[终态](Status.txt)、[套件状态](SuiteStatus.txt)、[原生刷新](RefreshStatus.txt)、[源码SHA](MeasuredSource-SHA256.txt)、[证据SHA](Evidence-SHA256.txt)。首轮0组失败源于EditMode没有运行时工厂注册，保留失败及测试源码，改为既有基准的明确构造函数后完整复测，未改生产算法。']
(p/'UnifiedPerformanceReport.md').write_text('\n'.join(lines)+'\n')

