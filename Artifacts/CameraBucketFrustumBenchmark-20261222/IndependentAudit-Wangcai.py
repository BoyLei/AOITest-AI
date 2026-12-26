from pathlib import Path
import csv, hashlib, collections, statistics, re, math, struct, zlib
p=Path(__file__).parent
run='20261221T160606272Z'
assert p.joinpath('Status.txt').read_text().strip()==f'PASS {run} groups=6/6 skipped=0'
assert p.joinpath('SuiteStatus.txt').read_text().strip()==f'PASS regression and performance completed; restored EditMode; PASS {run} groups=6/6 skipped=0'
rows=list(csv.DictReader(p.joinpath('Samples.csv').open()))
assert len(rows)==720 and {x['run_id'] for x in rows}=={run}
groups=collections.defaultdict(list);shared=collections.defaultdict(set);auth=collections.defaultdict(set)
common=('lease_hash','inside','preview','desired','leases','exact_pass_oracle','prefetched','pending','retained','denied','rents','returns')
def eq(a,b): return math.isnan(a) and math.isnan(b) or math.isclose(a,b,rel_tol=5e-8,abs_tol=1e-8)
for x in rows:
 k=(x['renderer'],int(x['precise'])); groups[k].append(x)
 tick=int(x['tick'])
 assert re.fullmatch('[0-9A-F]{16}',x['lease_hash']) and x['oracle']=='PASS' and x['gc_thread_bytes']=='NA'
 assert int(x['authorized'])<=int(x['leases'])<=4096 and int(x['rents'])<=128 and int(x['prefetched'])<=256
 assert 0<=int(x['exact_pass_oracle'])<=int(x['authorized'])
 if k[1]:
  assert int(x['plane_tests'])==int(x['inside']) and float(x['planes_ms'])>0
  assert x['authorized']==x['exact_pass_oracle']
 else:
  assert int(x['plane_tests'])==0 and float(x['planes_ms'])==0
 shared[tick].add(tuple(x[c] for c in common))
 auth[(tick,k[1])].add(x['authorized'])
 assert eq(float(x['cpu_stage_ms']),sum(float(x[c]) for c in ('camera_pose_ms','bucket_ms','lease_ms','planes_ms','authorize_ms','publish_ms')))
assert len(groups)==6 and all(len(v)==1 for v in shared.values()) and len(shared)==120 and all(len(v)==1 for v in auth.values()) and len(auth)==240
for k,rs in groups.items():
 assert [int(x['tick']) for x in rs]==list(range(120))
 for i in range(1,120):
  assert int(rs[i]['leases'])==int(rs[i-1]['leases'])+int(rs[i]['rents'])-int(rs[i]['returns'])
lines=p.joinpath('Summary.txt').read_text().splitlines();assert lines[2]=='GC thread calibrated=False'
header=re.compile(r'(.+) precise=(True|False) oracle=120/120')
line_re=re.compile(r'([^:]+): count=(\d+) mean=(\S+) min=(\S+) max=(\S+) p50=(\S+) p95=(\S+) p99=(\S+) window=(\d+)/(\d+) overwritten=(\d+) rejected=(\d+) \| top5=(.+) \| bottom5=(.+)')
seen=set(); count_metrics=0;tie_order=0
for line in lines[3:]:
 m=header.fullmatch(line)
 if m:
  name,b=m.groups();k=(name,int(b=='True'));assert k not in seen;seen.add(k);g=groups[k];continue
 m=line_re.fullmatch(line);assert m,line
 name,count,mean,minv,maxv,p50,p95,p99,win,cap,over,reject,top,bottom=m.groups()
 v=[(float(x[name]),int(x['tick'])) for x in g if x[name]!='NA'];n=len(v)
 assert tuple(map(int,[count,win,cap,over,reject]))==(n,n,120,0,120-n)
 ordered=sorted(a for a,t in v)
 exp=[statistics.fmean(ordered),ordered[0],ordered[-1],*[ordered[math.ceil(q*n)-1] for q in (.5,.95,.99)]] if n else [math.nan]*6
 assert all(eq(float(a),b) for a,b in zip([mean,minv,maxv,p50,p95,p99],exp)),line
 for actual,expected in ((top,sorted(v,key=lambda x:(-x[0],x[1]))[:5]),(bottom,sorted(v,key=lambda x:(x[0],x[1]))[:5])):
  actual=[] if actual=='n/a' else [(float(a.split('@frame=')[0]),int(a.split('@frame=')[1])) for a in actual.split(', ')]
  assert len(actual)==len(expected) and len({b for a,b in actual})==len(actual) and all(eq(a,c) for (a,b),(c,d) in zip(actual,expected))
  vals={t:a for a,t in v};assert all(b in vals and eq(a,vals[b]) for a,b in actual)
  tie_order+=([b for a,b in actual]!=[b for a,b in expected])
 count_metrics+=1
assert len(seen)==6 and count_metrics==132
# Independent standard-library PNG decoder for fixture's RGB8 non-interlaced PNG; CRC validation.
def png_count(file):
 data=file.read_bytes();assert data[:8]==b'\x89PNG\r\n\x1a\n'
 i=8;z=[];w=h=0
 while i<len(data):
  n=struct.unpack('>I',data[i:i+4])[0];kind=data[i+4:i+8];block=data[i+8:i+8+n]
  crc=struct.unpack('>I',data[i+8+n:i+12+n])[0]
  assert (zlib.crc32(kind+block)&0xffffffff)==crc
  i+=n+12
  if kind==b'IHDR':
   w,h,depth,color,compression,filt,interlace=struct.unpack('>IIBBBBB',block)
   assert (depth,color,compression,filt,interlace)==(8,2,0,0,0)
  if kind==b'IDAT':z.append(block)
  if kind==b'IEND':break
 raw=zlib.decompress(b''.join(z));stride=w*3;assert len(raw)==h*(stride+1)
 prev=bytearray(stride);count=0
 for y in range(h):
  f=raw[y*(stride+1)];line=bytearray(raw[y*(stride+1)+1:(y+1)*(stride+1)])
  assert 0<=f<=4
  if f:
   for j in range(stride):
    a=line[j-3] if j>=3 else 0;b=prev[j];c=prev[j-3] if j>=3 else 0
    if f==1:pred=a
    elif f==2:pred=b
    elif f==3:pred=(a+b)//2
    else:
     k=a+b-c; opts=(abs(k-a),abs(k-b),abs(k-c));pred=(a,b,c)[opts.index(min(opts))]
    line[j]=(line[j]+pred)&255
  count+=sum(line[j]>220 and line[j+1]>220 and line[j+2]>220 for j in range(0,stride,3))
  prev=line
 return w,h,count
pixels=list(csv.DictReader(p.joinpath('Pixels.csv').open()));assert len(pixels)==18 and {x['run_id'] for x in pixels}=={run}
pxhash=collections.defaultdict(set);pxkeys=set(); image_hashes=[]
for x in pixels:
 k=(x['renderer'],int(x['precise']),int(x['tick']))
 assert k not in pxkeys;pxkeys.add(k)
 assert k[:2] in groups and k[2] in (0,59,119)
 file=p.joinpath(x['image_file'])
 w,h,c=png_count(file)
 assert (w,h,c)==(int(x['width']),int(x['height']),int(x['bright_white_pixels'])) and (w,h)==(640,360)
 digest=hashlib.sha256(file.read_bytes()).hexdigest();pxhash[k[2]].add(digest);image_hashes.append((file.name,digest))
assert len(pxkeys)==18 and len(pxhash)==3 and all(len(v)==1 for v in pxhash.values())
assert len({d for n,d in image_hashes})==3
def metric(rs,field):
 a=sorted(float(x[field]) for x in rs);n=len(a)
 return statistics.fmean(a),a[math.ceil(.95*n)-1],a[math.ceil(.99*n)-1]
def fmt(a):return '/'.join(f'{v:.3f}' for v in a)
print('PASS',len(rows),len(groups),len(shared),count_metrics,'tie order',tie_order,'pixels',len(pixels),'unique image SHA',len({h for n,h in image_hashes}))
t='''# 旺财｜粗/精相机视锥独立证据审计
2026-12-22，Mac；RunID 20261221T160606272Z。Unity 2022.3.62f3c1 Apple M1 Pro Built-in PlayMode，640×360真实离屏 Camera.Render，静态实体，三渲染方式粗/精各一组，20热身+120采样。仅只读原始结果和源码；未重开Unity、未修改源。
- 6/6组、720唯一采样；SuiteStatus明确 restored EditMode，0跳过；不混其他失败或测试版本。
- 120个逐tick的SharedHash在全部粗/精模式、三renderer完全相同；hash涵盖Inside/Preview/Desired实体和Active租约ID/slot。12项共享计数/哈希一致，授权数量同模式一致、精判授权数量与独立exact oracle一致、粗判授权≥精判，逐帧租约守恒及128新建预算正确。真实实体ID列表/相机坐标未单独导出，外部不能独立重造hash或完整重跑轨迹；源码Pose按相同tick固定，Unity运行时共享hash校验覆盖热身。
- 粗模式plane_tests=0且planes_ms=0；精模式plane_tests=Inside.Count，所有样本精判耗时>0。两者皆执行计时区间外的exact oracle，不能称粗模式完全没有任何GeometryUtility调用，只是被测粗授权链不做额外平面测试。
- 132指标组 count/mean/min/max/p50/p95/p99、top5/bottom5及样本tick重新计算通过；CPU stage等于pose+bucket+lease+planes+authorize+publish，未把Camera.Render wall加进CPU stage。Camera.Render wall仅CPU调用墙钟，不是独立GPU计时/帧率；GC校准False，全部NA。
- PNG标准库独立解码：校验18个文件CRC、RGB8 640×360数据、逐像素 r/g/b>220 真实计数，全部与Pixels.csv一致；tick 0/59/119各六个文件SHA完全相同，3种唯一图像。此结果证明三采样姿态最终像素一致，但画面由Unity正常裁剪也可解释，不能以像素衡量授权实体数量/GPU负载；不声称18张互异画面或所有120帧逐像素等价。
\n## 性能表（均值/P95/P99，ms）\n\n| renderer | precise | CPU stage | Camera.Render wall | bucket | planes | publish | mean authorized | mean plane tests |\n|---|---|---|---|---|---|---|---:|---:|\n'''
for k,rs in groups.items():
 print(k,fmt(metric(rs,'cpu_stage_ms')),fmt(metric(rs,'camera_render_wall_ms')),fmt(metric(rs,'planes_ms')),metric(rs,'authorized')[0],metric(rs,'plane_tests')[0])
 t+=f'| {k[0]} | {k[1]} | {fmt(metric(rs,"cpu_stage_ms"))} | {fmt(metric(rs,"camera_render_wall_ms"))} | {fmt(metric(rs,"bucket_ms"))} | {fmt(metric(rs,"planes_ms"))} | {fmt(metric(rs,"publish_ms"))} | {metric(rs,"authorized")[0]:.1f} | {metric(rs,"plane_tests")[0]:.1f} |\n'
t+='\n## 文件SHA-256\n'
for name in ('Status.txt','SuiteStatus.txt','RefreshStatus.txt','Samples.csv','Summary.txt','Pixels.csv'):
 t+=f'- {name}: {hashlib.sha256(p.joinpath(name).read_bytes()).hexdigest()}\n'
for name,digest in sorted(image_hashes):t+=f'- {name}: {digest}\n'
p.joinpath('IndependentReview-Wangcai.md').write_text(t)
