import csv,pathlib,math,statistics,sys
p=pathlib.Path('.')
rows=list(csv.DictReader((p/'ActualIndexSamples.csv').open()))
summary=list(csv.DictReader((p/'MetricSummary.csv').open()))
data={(int(r['scenario']),int(r['precise']),r['implementation'],r['metric']):r for r in summary if r['repeat']=='all'}
names=['静止','10%轻移','100%移动','反复跨格/尺寸','死生与旧代','同格Yaw','平移/回返','预览开闭']
lines=['# 004跨帧双层观察状态 vs 003松散双层网格：云端实际索引托管性能',
'2026-12-22 00:40 SGT；狗子。96组、每组120样本、3重复，11,520有效样本，5,760对严格匹配。仅.NET10 Release托管、真实冻结003原始index与004四源码；Vector3/Bounds为强子独立最小几何替身，精确predicate为合成旋转矩形，未运行Unity、真实相机投影/资源/租约/授权发布/渲染。不能当最终Unity性能数据。',
'## 结论',
'静止、粗yaw、粗pan和预览开闭总体节省；但轻移粗、满移双模式、死生及精yaw/pan存在回退，高dirty日志分配消耗是重要风险。所有原始计时都纳入真实Queue/Flush/Journal/观察判定。004.1尚未测，应复用journal或优化dirty高密度路径并保持语义/独立真值；不可只因静止节省而直接宣称普适优化。',
'## 条件和口径',
'200×200m，1.5m间距，17,689逻辑实体，索引默认fine8/coarse32/fatMargin1，0.3m普通实体，跨格场景扩大体型；固定20预热/120计时，三seed 72943/73044/73145，AB/BA交错。合成观察半径内24m/外32m，Yaw变更仅精确谓词变化。双观察者拥有独立观察历史；远端预览坐标固定165m，在P8启停，不是实际预览摄像机渲染或共享资源租约测试。',
'旧003: 冻结Baseline/IncrementalLooseGridCandidate.cs，仅将类名改Legacy用于同程序集对照（原始副本和SHA保留），每帧真实QueryBucketMembers两次+独立集合+精确谓词测试。新004: BeginObserverFrame→真实Queue～Flush→Seal→AoiGridObserver.Advance→AoiObserverHistory状态差和精确缓存。旧基线不是强制重算正常AoiDemo全部业务；本测试特意同输入每帧比较观察核心，产品真实调度另测。事件源trace预生成计时外、实际队列/索引/日志创建计时内；独立oracle和输出CSV不计时。',
'指标：observer_core=两观察者区域/成员/精确资格；slice E2E=真实输入变更与索引Queue/Flush/Journal + observer_core。不是完整AOITest E2E，缺租约及表现。GC为.NET线程分配计数，不是Unity GC collection。百分比=(003-004)/003×100，正=耗时/访问减少，负=回退；分母0/原缺指标NA。',
'## 三重复聚合耗时（毫秒）',
'| 场景 | 模式 | Core 003→004 | Core改善% | Slice E2E 003→004 | E2E改善% | E2E P95 003→004 | P95改善% | E2E P99 003→004 | P99改善% |',
'|---|---|---:|---:|---:|---:|---:|---:|---:|---:|']
def read(s,prec,imp,m,k='mean'):return float(data[s,prec,imp,m][k])
def pp(a,b):return f'{(a-b)*100/a:+.2f}%' if a else 'NA'
def pair(s,pr,m,k='mean'):
    a=read(s,pr,'003',m,k);b=read(s,pr,'004',m,k);return f'{a:.3f}→{b:.3f}',pp(a,b)
for s in range(1,9):
    for pr in range(2):
        cells=[names[s-1],['粗','精'][pr]]
        for m,k in [('observer_core_ms','mean'),('slice_wall_ms','mean'),('slice_wall_ms','P95'),('slice_wall_ms','P99')]:cells.extend(pair(s,pr,m,k))
        lines.append('| '+' | '.join(cells)+' |')
lines+=['','## 实际访问量及GC（每帧均值）','旧003未暴露原始桶扫描/成员访问计数，旧列必须NA。new retainedDeltaVisits包括实际保留格的日志条目访问；uniqueCandidates为同一快照原查询的内+外去重槽总数（两个观察者相加），旧/新严格一致。授权只是观察显示资格，不代表已实际创建/绘制。','| 场景 | 模式 | unique候选（相同） | 004桶扫描 | 004桶成员访问 | 004保留差量 | 精确次数003→004 | 线程分配Bytes003→004 |','|---|---|---:|---:|---:|---:|---:|---:|']
for s in range(1,9):
    for pr in range(2):
        cells=[names[s-1],['粗','精'][pr]]+[f"{read(s,pr,imp,m):.1f}" for imp,m in [('004','unique_candidates'),('004','bucket_scans'),('004','bucket_member_visits'),('004','retained_delta_visits')]]
        cells+=[f"{read(s,pr,'003','exact_tests'):.1f}→{read(s,pr,'004','exact_tests'):.1f}",f"{read(s,pr,'003','gc_thread_bytes'):.0f}→{read(s,pr,'004','gc_thread_bytes'):.0f}"]
        lines.append('| '+' | '.join(cells)+' |')
lines+=['','## 正确性与退化',
'每个有效样本比较同索引快照的全量QueryBucketMembers结果，外区排除Inside；004历史区域/显示资格逐项对真值、旧代退出。另外对独立003和004索引的5,760组trace/state hash、alive、事件/accepted/rejected、reindexed/桶增删、Inside/Preview/授权/unique候选逐帧一致性均PASS。静止候选每一计时帧桶访问、桶成员访问与精确测试=0。没有真实Unity几何、资源租约或GPU正确性结论。',
'最差均值回退为满移动精（E2E +72.41%耗时，observer_core +581.48%），最差尾部为死生粗P99 0.407→4.155ms（+919.67%耗时）；满移精P99 6.874→15.495ms（+125.41%）。单机云端多任务和GC噪声可能影响尾部，三重复每组独立结果应一并检查；不能只报告最佳数值。静止精虽显著降时但.NET分配80→440B，说明日志结构仍有固定每帧分配；10%约144→102,640B，满移737→1.97MB/frame。GC不是本轮唯一原因，精确候选遍历/字典访问也需独立测。',
'## 证据及复现',
'[原始数据](ActualIndexSamples.csv)、[完整每指标高低5及P95/P99](MetricSummary.csv)、[每组/聚合改善率](Improvement.csv)、[汇总摘要](ActualIndexSummary.txt)、[冻结源SHA](FrozenSources-SHA256.txt)、[证据SHA](Evidence-SHA256.txt)。冻结旧003和新004源码独立复制，归档中不得把替身当生产源。Cloud实际编译0错误/0警告，driver门禁1/1 0违规。真实Mac Unity同配置003/004对比尚未执行，不拿001/002历史报告直接算提升。']
(p/'ActualIndexReport.md').write_text('\n'.join(lines)+'\n')
