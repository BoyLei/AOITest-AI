import csv,pathlib
p=pathlib.Path('.')
lines=['# 004.2格缓存、直接精判及按需BodyDirty：云端实际索引对照',
'2026-12-22；真实索引源，.NET10 Release；仅Vector3/Bounds及视域谓词替身，非Unity实测。004.2默认96组11,520样本，显式captureBodyDirty=false48组5,760样本；每组20预热120样本，3重复，全部PASS；合计8,640配对trace/state及事件/桶/区域/授权等严格一致。源码独立冻结，不改004/004.1原报告与原始数据。百分比基线为本轮同条件003，跨轮004/004.1→004.2绝对时差不可当严格同轮提升。',
'## 默认captureDeltas=true（003→004.2）','所有指标定义与003/004正式云索引报告相同；Slice E2E包含事件/真实索引/日志/观察核心，缺租约和实际表现；GC字段为.NET线程分配字节，不代表暂停。所有P95/P99和重复可查原CSV。']
for stem,candidate,title in [('DefaultSamples','0042','默认全矩阵'),('BodyOffSamples','0042-body-off','显式不记录BodyDirty（精选轻移/满移/Yaw/Pan，精确模式必重测当前Inside）')]:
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
'004.2默认静止粗/精减少96.44%/98.20%，粗Yaw减少98.21%，精Yaw减少19%；跨格、死生、预览继续受益。默认满移仍退化29.82%/21.52%，轻移精和精Pan退化，不能宣称普适更快。BodyDirty-off在粗轻移+22.22%、粗满移-5.75%，满移分配约930B（默认17.26KB）。精模式BodyDirty-off要求全Inside重测，轻移精-0.18%，满移精-23.99%，不能默认无条件启用；仅已知相机变化需要全判时或有实测高dirty判定策略再考虑。默认和body-off分别与各自同时段003匹配，跨两轮绝对耗时不直接作差。',
'原004/004.1独立GC诊断表明GC暂停并非唯一原因；本轮不复用旧暂停数据当004.2实测。分配量是.NET线程分配，不是暂停。',
'## 原始证据',
'[默认原始](DefaultSamples.csv)、[默认完整统计](DefaultSamples-MetricSummary.csv)、[默认改善](DefaultSamples-Improvement.csv)、[Body-off原始](BodyOffSamples.csv)、[Body-off统计](BodyOffSamples-MetricSummary.csv)、[Body-off改善](BodyOffSamples-Improvement.csv)、[源码SHA](FrozenSources-SHA256.txt)、[证据SHA](Evidence-SHA256.txt)。']
(p/'0042-Report.md').write_text('\n'.join(lines)+'\n')
