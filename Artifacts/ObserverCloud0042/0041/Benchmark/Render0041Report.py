import csv,pathlib
p=pathlib.Path('.')
lines=['# 004.1日志池化及显式退路云端实际索引对照',
'2026-12-22；真实索引源，.NET10 Release；仅Vector3/Bounds及视域谓词替身，非Unity实测。004.1默认96组11,520样本，显式captureDeltas=false36组4,320样本；每组20预热120样本，3重复，全部PASS；合计7,920配对trace/state及事件/桶/区域/授权等严格一致。源码独立冻结，不改004原报告与原始数据。百分比基线为本轮同条件003，跨轮004→004.1绝对时差不可当严格同轮提升。',
'## 默认captureDeltas=true（003→004.1）','所有指标定义与003/004正式云索引报告相同；Slice E2E包含事件/真实索引/日志/观察核心，缺租约和实际表现；GC字段为.NET线程分配字节，不代表暂停。所有P95/P99和重复可查原CSV。']
for stem,candidate,title in [('DefaultSamples','0041','默认全矩阵'),('FallbackSamples','0041-full-rebuild','显式不记录delta，重建观察快照（精选轻移/满移/死生）')]:
 d={(int(r['scenario']),int(r['precise']),r['implementation'],r['metric']):r for r in csv.DictReader((p/(stem+'-MetricSummary.csv')).open()) if r['repeat']=='all'}
 names=['静止','轻移10%','满移100%','跨格/尺寸','死生','Yaw','Pan','预览开闭']
 lines+=['','### '+title,'| 场景 | 粗精 | Core旧→新ms | Slice E2E旧→新ms | E2E减少% | P95旧→新ms | P99旧→新ms | 分配B旧→新 |','|---|---|---:|---:|---:|---:|---:|---:|']
 def v(s,pr,impl,m,k):return float(d[s,pr,impl,m][k])
 def pair(s,pr,m,k='mean',integer=False):
  a,b=v(s,pr,'003',m,k),v(s,pr,candidate,m,k)
  return f'{a:.0f}→{b:.0f}' if integer else f'{a:.3f}→{b:.3f}'
 for s in sorted({k[0] for k in d}):
  for pr in range(2):
   a,b=v(s,pr,'003','slice_wall_ms','mean'),v(s,pr,candidate,'slice_wall_ms','mean')
   cells=[names[s-1],['粗','精'][pr],pair(s,pr,'observer_core_ms'),pair(s,pr,'slice_wall_ms'),f'{100*(a-b)/a:+.2f}%',pair(s,pr,'slice_wall_ms','P95'),pair(s,pr,'slice_wall_ms','P99'),pair(s,pr,'gc_thread_bytes',integer=True)]
   lines.append('| '+' | '.join(cells)+' |')
lines+=['','## 结论与风险',
'池化后轻移分配约1.1KB、满移17.36KB、死生775B，较旧004隔离轮103KB/1.97MB/45KB明显降低。默认模式轻移粗、跨格、死生、静止、粗Yaw/Pan及预览总体受益；满移仍-15.90%/-26.99%，精Yaw/Pan仍退化；旧003在同源托管场景仍是重要基线。显式fallback在6个精选组均值都比同期003慢，不能只因低GC便认定为自动高负载策略。保持默认增量和真实Unity再验，不直接凭此面向生产部署。',
'独立GC专项另有两份版本固定数据，004真实测量窗口存在Gen收集及暂停；004.1满移精0次收集仍有耗时回退，故不能归因于GC一项。详见同级AoiObserverGcDiagnostics目录说明。',
'## 原始证据',
'[默认原始](DefaultSamples.csv)、[默认完整统计](DefaultSamples-MetricSummary.csv)、[默认改善](DefaultSamples-Improvement.csv)、[退路原始](FallbackSamples.csv)、[退路统计](FallbackSamples-MetricSummary.csv)、[退路改善](FallbackSamples-Improvement.csv)、[源码SHA](FrozenSources-SHA256.txt)、[证据SHA](Evidence-SHA256.txt)。']
(p/'0041-Report.md').write_text('\n'.join(lines)+'\n')
