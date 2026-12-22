from pathlib import Path
import csv,statistics as st,sys,math
from collections import defaultdict
p=Path(__file__).resolve().parent; small='--small' in sys.argv; d=p/('small' if small else 'raw'); report=p/('small-report' if small else 'report');report.mkdir(exist_ok=True)
def write(file,head,rows):
 with (report/file).open('w') as fp: w=csv.writer(fp);w.writerow(head);w.writerows(rows)
def q(a):return sorted(a)[math.ceil(.95*len(a))-1]
def stats(rs,col='full_ms'):
 a=[float(r[col]) for r in rs];return st.mean(a),q(a)
def gain(n,o):return 100*(n/o-1) if o else float('nan')
runs={}
for f in d.glob('[KU]-*.csv'):
 lane,seed,order,arm=f.stem.split('-'); rs=list(csv.DictReader(f.open()));assert len(rs)==240 and [int(r['tick']) for r in rs]==list(range(60,300))
 runs[lane,int(seed),int(order),arm]=rs
assert len(runs)==(4 if small else 16)
seeds=[0] if small else [0,1];by=defaultdict(list);phaseNames={'K':['all','commit','ordinary','no-commit-3rd'],'U':['all','sync','ordinary']};pairs=[]
def selected(l,group,r):
 t=int(r['tick']);return {'all':True,'commit':t%12==0,'ordinary': t%12!=0 if l=='K' else t%3!=0,'no-commit-3rd':t%3==0 and t%12!=0,'sync':t%3==0}[group]
for lane in 'KU':
 for seed in seeds:
  for pair in ([0] if small else [0,1]):
   g={k[-1]:v for k,v in runs.items() if k[0]==lane and k[1]==seed and k[2]//2==pair};assert set(g)=={'O','N'}
   a,n=g['O'],g['N']
   for ro,rn in zip(a,n):
    fixed=['tick','trace','main_truth','remote_truth']+(['truth','command_count','samples','TotalActualBodyWrites','TotalPublishedFinalBodyCount'] if lane=='K' else ['state','event_count','published_body_count','actual_body_writes','spatial_reindexes','spatial_enqueues','bucket_add','bucket_remove','main_extra','remote_extra','p_checks','p_formal_checks','p_builds','grow_attempt','grow_ok'])
    for col in fixed:assert ro[col]==rn[col],(lane,seed,pair,ro['tick'],col,ro[col],rn[col])
    if lane=='U':
     for table in [ro,rn]:assert sum(int(v) for k,v in table.items() if k.startswith('TotalT200'))==0,'unknown input incorrectly granted promise'
    else:
     for t in [ro,rn]:assert int(t['samples'])==int(t['n'])==int(t['TotalActualBodyWrites'])==int(t['TotalPublishedFinalBodyCount'])
   om,op=stats(a);nm,np=stats(n);pairs.append([lane,seed,pair,om,nm,gain(nm,om),op,np,gain(np,op)])
   for arm,rs in g.items():
    for label in phaseNames[lane]:by[lane,arm,label]+= [r for r in rs if selected(lane,label,r)]
write('paired.csv',['lane','seed','orderpair','Omean','Nmean','percent_mean','Op95','Np95','percent_p95'],pairs)
work=[];duration=[];stages=[]
for (lane,arm,phase),rs in by.items():
 for key in rs[0]:
  if key.startswith('Total') or key in ['command_count','samples','event_count','bucket_add','bucket_remove','adds','removes','main_extra','remote_extra','main_truth','remote_truth','exact_tests','server_packets']:work.append((lane,arm,phase,key,sum(int(r[key]) for r in rs)))
  if key.endswith('_ms') and key!='window_ms':stages.append((lane,arm,phase,key,*stats(rs,key)))
 duration.append([lane,arm,phase,len(rs),*stats(rs)])
write('work.csv',['lane','arm','phase','metric','total'],work);write('stages.csv',['lane','arm','phase','field','mean','P95'],stages);write('timing.csv',['lane','arm','phase','count','mean','P95'],duration)
ct={(l,a,ph,k):v for l,a,ph,k,v in work}
# Signed time widths counted when issued, even if cancelled or excess computation: not actually skipped frames.
def ct0(l,a,k):return ct[l,a,'all',k]
def per(l,a):
 return by[l,a,'all']
lines=['# 客户端真实200ms控制器与旧50ms插值的独立对照','同Linux .NET10同程序集；策略O=v3.2桶内扩A+同一控制器入口；N=T200实验。K生产指令定时生成受控真实路径，所有产品臂均接收同一指令并承担传递、发布、查询成本，独立真值不回供；U不提供此种计划，保留原20/60Hz输入。控制组不混算，结果不是Unity实机。']
for l in 'KU':
 lines.append('\n## '+('K：当前时刻真正拥有未来200ms客户端路径' if l=='K' else 'U：逐次收到50ms段，不预知其后'))
 for ph in phaseNames[l]:
  o,op=stats(by[l,'O',ph]);n,np=stats(by[l,'N',ph]);lines.append(f'- {ph} 每臂{len(by[l,"O",ph])}帧：平均 {o:.4f}→{n:.4f}ms（{gain(n,o):+.2f}%）；P95 {op:.4f}→{np:.4f}ms（{gain(np,op):+.2f}%）。')
 for row in pairs:
  if row[0]==l:lines.append(f'- seed{row[1]} 镜像{row[2]}平均 {row[3]:.4f}→{row[4]:.4f}ms（{row[5]:+.2f}%），P95 {row[6]:.4f}→{row[7]:.4f}ms。')
 for k in ['TotalT200PlanBuilds','TotalT200InA','TotalT200GrowFull','TotalT200Prefix','TotalT200Fallbacks','TotalT200Skips','TotalT200SignedFrames','TotalT200Due','TotalT200DueFull','TotalT200DuePrefix','TotalT200Revokes','TotalT200ActualChecks','TotalT200IssueContains','TotalT200IssueRange','TotalT200MemberChecks','TotalT200MetaGrowth','TotalT200DueActualMetaGrowth','TotalT200BodyQueues','TotalActualBodyWrites','TotalSpatialEnqueues','TotalSpatialReindexes','TotalDualAreaChecks','TotalDualActualFormalChecks',('adds' if l=='K' else 'bucket_add'),('removes' if l=='K' else 'bucket_remove'),'main_extra','remote_extra','main_truth','remote_truth']:
  lines.append(f'- {k}：{ct0(l,"O",k):,}→{ct0(l,"N",k):,}')
 for s in ['begin_ms','samples_ms','command_ms','queue_ms','flush_ms','seal_ms','query_ms','observer_ms']:
  if s not in per(l,'N')[0]:continue
  lines.append(f'- {s}均值 {stats(per(l,"O"),s)[0]:.4f}→{stats(per(l,"N"),s)[0]:.4f}ms。')
 if l=='K':
  lines.append('计划首帧签发成本与11个普通发布分列；SignedFrames是批准的区间长度之和，不代替真正执行的Skips。TotalT200BodyQueues为新路径自己的发布队列，不得将TotalSpatialEnqueues下降误解为完全未入队。')
 if not small:
  vals=[r for r in pairs if r[0]==l]
  loo=[gain(sum(x[4] for x in vals if x!=e),sum(x[3] for x in vals if x!=e)) for e in vals];lines.append('配对敏感性：轮流拿掉一整个镜像对，仅作波动检查，均值差范围 '+f'{min(loo):+.2f}%～{max(loo):+.2f}%；正式保留全部轮次。')
if not small:
 prior={(r['arm'],r['phase'],r['counter']):int(r['total']) for r in csv.DictReader((p.parent/'reference/S1-counts.csv').open())}
 for col in ['event_count','actual_body_writes','p_checks','p_formal_checks','grow_ok','spatial_enqueues','spatial_reindexes','bucket_add','bucket_remove','main_truth','remote_truth']:
  actual=sum(int(r[col]) for r in per('U','O')); assert actual==prior['O','all',col],(col,actual,prior['O','all',col])
 lines.append('U输入和正式v3.2历史O的11项计数逐项复核，无替换轨迹。两组本轮均按每帧两个独立观察者、全实体实际B与精确ID检查；K粗候选允许保守增加，U两臂还额外检查粗集合摘要与计数逐帧一致。')
(report/'REPORT.md').write_text('\n'.join(lines)+'\n');print('\n'.join([l for l in lines if '每臂' in l or l.startswith('- seed') or l.startswith('配对敏感性') or l.startswith('- TotalT200PlanBuilds') or l.startswith('- TotalT200Skips')]))
