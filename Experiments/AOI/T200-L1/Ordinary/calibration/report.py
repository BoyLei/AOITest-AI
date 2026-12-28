import csv,hashlib,io,json,math,statistics,sys,zipfile
from pathlib import Path
d=Path(__file__).resolve().parent
rows=[json.loads(t)for t in (d/'summaries.jsonl').read_text().splitlines()]
def mode(o,w,p): return f'{o}人/'+('宽' if w else '窄')+('/动' if p else '/静')
names=[(2,0,0),(1,0,0),(4,0,0),(2,1,0),(2,0,1),(2,1,1)]
out=d/'delivery';out.mkdir(exist_ok=True)
keys=['on_mean_ms','off_mean_ms','delta_ms','delta_percent','n_improved_of_4','repeat_min','repeat_max','on_p95_rep_mean','off_p95_rep_mean','flush_delta_ms','sample_delta_ms','query_delta_ms','on_exact','off_exact','on_dirty','off_dirty','on_alloc','off_alloc']
with(out/'summary.csv').open('w')as f:
 w=csv.writer(f);w.writerow(['observers','wide','pan','movement_pct',*keys])
 for r in rows:
  a,b,c=r['on'],r['off'],r['differences'];x=b['full']-a['full'];get=lambda k:b[k]-a[k]
  w.writerow([r['observers'],r['wide'],r['pan'],r['ratio'],a['full'],b['full'],x,100*x/a['full'],sum(t<0 for t in c),min(c),max(c),a['p95'],b['p95'],get('flush'),get('sample'),get('query'),a['exact'],b['exact'],a['dirty'],b['dirty'],a['alloc'],b['alloc']])
def matrix(cell,title):
 z=['## '+title,'','移动率 | '+' | '.join(mode(*k)for k in names),'---|'+'|'.join(['---:']*len(names))]
 for ratio in (0,5,10,20,30,50,75,100):
  m={ (r['observers'],r['wide'],r['pan']):r for r in rows if r['ratio']==ratio }
  z.append(str(ratio)+'% | '+' | '.join(cell(m[k])if k in m else '待测' for k in names))
 return '\n'.join(z)
des='''# 普通帧 BodyDirty：在什么负载下适合不写逐实体日志？

本报告仅测「记录或不记录观察者 BodyDirty 清单」。两侧均保留实际坐标写入、发布、空间变更、精确观察者可见性兜底。**不写日志不是忽略移动，也不是跳过观察者。** 环境：同一云端 Linux 单核8，.NET 10.0.100 Release 模拟，非 Unity。固定17,689个实体、200ms连续指令、60Hz移动采样；不把12帧一次的指令帧混入结论。

独立变量为移动比例(8档)、观察者数(1/2/4)、可见区域与镜头。窄视域首位24×24m、次位20×20m，宽视域边长为窄的2.5倍，空间密度不变。动态镜头每3帧平移0.4m并周期折返（其余帧固定）。6个组合不是所有因素的完整笛卡尔积。不同数目观察者的位置不全相同，不能把对比当成单一观察者放大倍数。

每格两种子、两组互补窗口顺序，各进程内按12帧区间 ABBA/反ABBA 切换捕获开关。预热48帧、实测96帧；每个计时进程每侧40个普通帧，剔除指令帧和紧随的一帧。按同进程成对的平均差判断趋势（每格四个差值），不是跨机百分比。性能、逐帧验证分离。全帧真值逐实体比较实际位置、完整尺寸和各观察者独立精确相交；两套互补模式逐帧对照发布、观察事件与网格增删，单独含死亡/同槽跨代再生。性能进程只在结束验证真值，并每帧复核移动数量、登记、精确查询次数等是否与同模式的诊断运行一致。
'''
signed=lambda r:f"{r['off']['full']-r['on']['full']:+.3f}"
support=lambda r:str(sum(x<0 for x in r['differences']))+'/4'
exact=lambda r:f"{r['on']['exact']:.0f}→{r['off']['exact']:.0f}"
parts=[des,matrix(signed,'普通帧均值差：关逐实体日志 − 开日志，负数为快（ms/帧）'),matrix(support,'四个同进程差值中，关日志更快的次数（4/4不是统计显著性）'),matrix(exact,'每帧精确读取实体次数：开日志→关日志，此计数是观察者工作的解释量')]
parts.append('''## 判读与工程边界

不要从某格的均值符号直接选一个对所有场景固定的百分比。在同一移动比例下，观察人数、视域内候选数、镜头是否已迫使重查都会改变回退的额外成本；云端共用主机的细小差值还受噪声影响。建议先使用最近普通帧可测的已变更实体个数、每个观察者近期候选数及相机变化，比对“维护精确清单”与“遍查观察者候选”的代价；如引入动态策略，应加滞回，并独立核验观察者增删、镜头跳切和跨代生命周期。没有更改产品或默认开关。

完整 CSV 列出每格两侧均值、均值差、P95（4个重复各自求分位再平均，非总体分位）、Flush/Query/Sample 差、复核次数、日志条数与线程分配。无插桩的原始时序均保留；此处没有测变档策略自己的成本或真实 Unity 项目。''')
(out/'report.md').write_text('\n\n'.join(parts)+'\n')
if '--final' in sys.argv:
 assert len(rows)==48 and (d/'complete').is_file(); files=[d/'REPRO.md',d/'calibrate.py',d/'report.py',d/'complete',d/'experiment.log',d/'order.jsonl',d/'summaries.jsonl',*sorted((d/'raw').glob('*')),*sorted((d/'src'/'Prediction').glob('*.cs')),*[d/'src'/n for n in ('PerfMain.cs','GridStubs.cs','Runner.csproj','NuGet.Config')],out/'report.md',out/'summary.csv']
 pairs=[(hashlib.sha256(p.read_bytes()).hexdigest(),str(p.relative_to(d))) for p in files];(out/'manifest.sha256').write_text(''.join(f'{h}  {p}\n'for h,p in pairs))
 z=out/'Ordinary-BodyDirty-Calibration-Linux.zip'
 with zipfile.ZipFile(z,'w',zipfile.ZIP_DEFLATED,compresslevel=6)as a:
  for p in files+[out/'manifest.sha256']:a.write(p,str(p.relative_to(d)))
 print(len(rows),len(list((d/'raw').glob('*.csv'))),hashlib.sha256(z.read_bytes()).hexdigest(),z.stat().st_size)
