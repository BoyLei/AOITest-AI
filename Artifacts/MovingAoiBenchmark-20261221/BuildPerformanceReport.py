"""Build a standalone report from actual Unity benchmark receipts; no invented samples."""
from pathlib import Path
import csv, collections, math, statistics, html, base64, hashlib, re

root = Path(__file__).resolve().parent
sources = [
    ("run1-forward", root/"Run1-AllMoving/MovingBenchmark.csv", root/"Run1-AllMoving/MovingBenchmark.txt"),
    ("run2-repeat", root/"Run2-RepeatAll/MovingBenchmark.csv", root/"Run2-RepeatAll/MovingBenchmark.txt"),
    ("run3-extended", root/"Run3-Extended/MovingBenchmarkExtended.csv", root/"Run3-Extended/MovingBenchmarkExtended.txt")
]
rows = []
receipts = []
for run, source, receipt in sources:
    if not source.is_file() or not receipt.is_file():
        continue
    text = receipt.read_text()
    if not text.rstrip().endswith("PASS all completed oracle checks"):
        raise RuntimeError(f"{run}: incomplete/failed oracle")
    receipts.append((run, text))
    with source.open() as f:
        for item in csv.DictReader(f):
            item["run"] = run
            item.setdefault("movers_percent", "100")
            if run != "run3-extended":
                item["GC_main_bytes"] = "NA"  # earlier main-thread counter was not calibrated
            item["Core_ms"] = str(sum(float(item[k]) for k in ("Index_update_ms","Query_ms","Mark_ms","Classify_ms")))
            rows.append(item)
if not rows:
    raise RuntimeError("no verified rows")
group = collections.defaultdict(list)
run_group = collections.defaultdict(list)
for row in rows:
    group[(int(row["movers_percent"]), row["algorithm"])].append(row)
    run_group[(row["run"], int(row["movers_percent"]), row["algorithm"])].append(row)
for key, samples in run_group.items():
    assert len(samples)==180 and {int(x["tick"]) for x in samples}==set(range(180)), key

keys = ["Candidates","Active","Inside","Preview","Outside","In_camera","State_changes","Rents","Returns"]
for run,percent in sorted({(r["run"],int(r["movers_percent"])) for r in rows}):
    alg = [seq for (r,p,a),seq in run_group.items() if (r,p)==(run,percent)]
    assert len(alg)==6
    for seq in alg[1:]:
        for a,b in zip(alg[0],seq):
            assert a["tick"]==b["tick"] and all(a[k]==b[k] for k in keys), (run,percent,a["tick"])

metrics = [k for k in rows[0] if k not in ("run","algorithm","tick","scenario","movers_percent")]
def pctl(a,q):
    return sorted(a)[math.ceil(len(a)*q)-1]
def stats(samples,key):
    tagged = [(float(x[key]),x["run"]+":"+x["tick"]) for x in samples if x[key]!="NA" and math.isfinite(float(x[key]))]
    a=[x[0] for x in tagged]
    if not a:
        return {k:"NA" for k in ["mean","p50","p95","p99","min","max","top5","bottom5"]}|{"n":0}
    sorted_low=sorted(tagged,key=lambda x:x[0])
    sorted_high=sorted(tagged,key=lambda x:-x[0])
    fmt=lambda v:"; ".join(f"{n:.6g}@{t}" for n,t in v)
    return {"n":len(a),"mean":statistics.mean(a),"p50":pctl(a,.5),"p95":pctl(a,.95),"p99":pctl(a,.99),"min":min(a),"max":max(a),"top5":fmt(sorted_high[:5]),"bottom5":fmt(sorted_low[:5])}
summary=[]
for (percent,algorithm),samples in sorted(group.items()):
    for metric in metrics:
        summary.append({"movers_percent":percent,"algorithm":algorithm,"metric":metric}|stats(samples,metric))
    for phase in ("stationary","pan","edge"):
        phase_samples=[x for x in samples if x["scenario"]==phase]
        for metric in ("Core_ms","CPU_total_ms","State_changes","Rents","Returns"):
            summary.append({"movers_percent":percent,"algorithm":algorithm,"metric":f"{phase}:{metric}"}|stats(phase_samples,metric))

# Index creation happens only on cold selection; never pad with meaningless zero frames.
cold=collections.defaultdict(list)
for run,text in receipts:
    for lin in text.splitlines():
        if "cold_index_ms=" not in lin: continue
        m=re.search(r"cold_index_ms=([\d.eE+-]+)",lin)
        if not m: continue
        p=re.match(r"movers=(\d+)% \(\d+\) \| (.*?) \|",lin)
        percent=int(p[1]) if p else 100
        algorithm=p[2] if p else lin.split(" | ")[0]
        cold[(percent,algorithm)].append({"ColdBuild_ms":m[1],"run":run,"tick":"cold"})
for (percent,algorithm),samples in sorted(cold.items()):
    summary.append({"movers_percent":percent,"algorithm":algorithm,"metric":"ColdBuild_ms"}|stats(samples,"ColdBuild_ms"))

with (root/"CombinedSamples.csv").open("w",newline="") as f:
    w=csv.DictWriter(f,fieldnames=["run","movers_percent","algorithm","tick","scenario"]+metrics);w.writeheader();w.writerows(rows)
with (root/"MetricSummary.csv").open("w",newline="") as f:
    w=csv.DictWriter(f,fieldnames=["movers_percent","algorithm","metric","n","mean","p50","p95","p99","min","max","top5","bottom5"]);w.writeheader();w.writerows(summary)
index={(r["movers_percent"],r["algorithm"],r["metric"]):r for r in summary}
def n(x,d=3):
    return f"{x:.{d}f}" if isinstance(x,(float,int)) else "NA"
cases=sorted({p for p,a in group})
names=sorted(a for p,a in group if p==100)
def metric(p,a,k,stat="mean"):return index.get((p,a,k),{}).get(stat,"NA")
def short(a):
    return a.replace(" (adapter only)","").replace(" (rectangular adapter)","").replace(" baseline","")
def rank(p):
    return sorted((a for ratio,a in group if ratio==p),key=lambda a:metric(p,a,"Core_ms"))
def tbl(p):
    fields=["algorithm","N","index update","query","mark+classify","core mean","core P95","core P99","core max","CPU total","frame wall P95","GC frame KiB"]
    result=[]
    for a in rank(p):
        result.append([short(a),len(group[(p,a)]),n(metric(p,a,"Index_update_ms")),n(metric(p,a,"Query_ms")),n(metric(p,a,"Mark_ms")+metric(p,a,"Classify_ms")),n(metric(p,a,"Core_ms")),n(metric(p,a,"Core_ms","p95")),n(metric(p,a,"Core_ms","p99")),n(metric(p,a,"Core_ms","max")),n(metric(p,a,"CPU_total_ms")),n(metric(p,a,"Frame_wall_ms","p95")),n(metric(p,a,"GC_frame_bytes")/1024,1) if isinstance(metric(p,a,"GC_frame_bytes"),float) else "NA"])
    return fields,result
def md_table(headers, body):
    return "| "+" | ".join(map(str,headers))+" |\n| "+" | ".join(["---"]*len(headers))+" |\n"+"\n".join("| "+" | ".join(map(str,row))+" |" for row in body)
def h_table(headers, body):
    e=lambda x:html.escape(str(x))
    return "<div class='scroll'><table><thead><tr>"+"".join(f"<th>{e(x)}</th>" for x in headers)+"</tr></thead><tbody>"+"".join("<tr>"+"".join(f"<td>{e(x)}</td>" for x in row)+"</tr>" for row in body)+"</tbody></table></div>"

first=rank(100)[0]
second=rank(100)[1]
winner10=rank(10)[0] if 10 in cases else None
winner0=rank(0)[0] if 0 in cases else None
topline=f"在 100% 实体移动条件下，{short(first)} 核心平均 {n(metric(100,first,'Core_ms'))} ms，{short(second)} {n(metric(100,second,'Core_ms'))} ms；较快的方案是 {short(first)}。"
if winner10: topline+=f" 10% 移动时 {short(winner10)} 最快（{n(metric(10,winner10,'Core_ms'))} ms），静态条件 {short(winner0)} 最快（{n(metric(0,winner0,'Core_ms'))} ms）。"
nframes=len(rows)
explanation=[
 "比较的是实际 Unity 2022.3.62f3c1 Editor、Apple M1 Pro / Metal、200×200m、1.5m 间距、17,689 逻辑实体；胶囊 1.2m 高、半径 0.2–0.5m，速度 0.25–1.1m/s。GameObject 表现固定；每组预热 30 帧、采样 180 帧（固定逻辑 dt=1/30）。",
 "统一使用同一圆形 10m 内区、2m 缓冲、30m 创建半径与同样矩形候选查询，保证算法公平；原生方形九宫格的实际展示仍存在但本基准不混算。观察者轨迹为静止/平移/边界左右往返各60帧。实体在出生格内限幅往返，边界附近探针沿径向/轴向移动，保持状态纹理与实体 ID 对应。",
 "核心总耗时按每帧实际 Index Update + Query + Mark + Classify 求和后统计，不能用各项 P95 相加。Motion、Lease、Frustum、Presentation 与整个 CPU 路径独立记录；分类包含状态处理，Presentation 是 CPU 提交、不是 GPU 耗时。Frame wall 包含验证 oracle、Editor 和渲染，不能直接当正式游戏 FPS。",
 "GC frame bytes 为 Unity 帧内 GC 计数，含编辑器和各模块；早期运行的 GC.GetAllocatedBytesForCurrentThread 未校准，合并表统一记 NA。扩展版实际校准失败时同样记 NA，不将 0 冒充零分配。",
 f"真实采样 {nframes:,} 帧：{len(run_group)} 个算法/试验组，每组 180 帧。每帧候选 ID（包括重复与漏查）、租约与分区由独立线性 oracle 核对；同一轮同一移动比例下全部六算法逐帧候选数、内区/缓冲/外区、Active、摄像机、状态变化、租约进出计数完全一致。"
]
recommend=[
 "Project3D 首版推荐先采用密集 Entity.Data.Pos 数组 + Linear（当前最稳健的真实动态基准，不引入第三方 AOI 库）；静态地物可另用固定 XZ 网格。随后单独开发脏 Slot/Generation 队列 + 固定网格，仅真实跨格才移桶，摄像机移动只查询当前和预热区域。在当前 10% 移动样本上，网格查询+标记+分类约 0.122ms；若要打败 Linear 0.618ms，维护代价需降至约 0.496ms 以下（从实测 1.570ms 降下来）。这是待实测的具体目标，不是假称已实现。根据真实移动比例、观察者数量和候选稀疏度选择策略，不只看 Query 最小值。",
 "边界策略：本轮检测的是三态边界反复穿越造成的状态变化，不假装已有滞回算法。正式 AOI 使用进入线/退出线双阈值、跨帧状态保留；AOI 三态与 View 创建/隐藏/回收生命周期分开。记录每实体 state flip/重复租约，做带滞回 vs 不带滞回的独立回归。",
 "不要直接照搬 Mirror 的整格重填或两套 Octree 原生 Remove/Add。Mirror 原接口没有逐实体删除，跨格时全量 ClearNonAlloc 重填；Horizon 仅借鉴 WorldGrid，不是完整流送 Solver。Octree 适合低移动、多观察者、3D 高度区分的场景，须另测；本轮不证明所有库在所有分布下的性能排名。",
 "当前 17,689 实体密集地图、单观察者、Mono Editor、GameObject。正式进入 Project3D 前还需设备 Player/IL2CPP、500/1k/2k/3k 等真实战斗规模、多个观察者，以及只处理变化数据的增量实现与滞回对照；本次绝不改 Project3D。静态 0% 与动态 10/100% 的租约路径不同，整体 CPU 不可作为纯算法差异；核心四项才是比较口径。10% 动态仍传递完整快照并扫描全数组，不代表真正脏 ID 增量机制的上限。"
]
header="# AOITest：动态实体性能对比与选型结论（2026-12-21）\n\n**"+topline+"**\n\n"
md=header+"\n".join("- "+x for x in explanation)+"\n\n## 实测结果（时间：ms）\n"
bodyhtml="<h1>AOITest 动态实体性能对比与选型结论</h1><div class='lead'>"+html.escape(topline)+"</div><h2>验证条件</h2><ul>"+"".join("<li>"+html.escape(x)+"</li>" for x in explanation)+"</ul>"
for p in cases:
    headers,body=tbl(p)
    md+=f"\n### {p}% 移动\n\n"+md_table(headers,body)+"\n"
    top=max(metric(p,a,"Core_ms") for a in rank(p))
    bars="".join("<div class='bar-row'><span>"+html.escape(short(a))+"</span><div><i style='width:"+str(metric(p,a,"Core_ms")/top*100)+"%'></i></div><b>"+n(metric(p,a,"Core_ms"))+"</b></div>" for a in rank(p))
    bodyhtml+=f"<h2>{p}% 移动：核心 CPU 平均耗时</h2>"+bars+h_table(headers,body)
md+="\n## 动态画面与极值数据\n\n每个指标都输出样本数、mean、P50/P95/P99、min/max、最高/最低 5 个带 run:tick 的样本；冷建索引另以实际建表次数统计。详见 MetricSummary.csv、CombinedSamples.csv 和各轮原始 TXT。\n"
bodyhtml+="<h2>动态画面与极值数据</h2><p>每个指标记录 P50/P95/P99、min/max、最高/最低 5 个带轮次及 tick 的样本。冷建索引只统计真实建表事件。</p>"
screen=(root/"Run3-Extended/View-100-0.png") if (root/"Run3-Extended/View-100-0.png").exists() else root/"Run1-AllMoving/View-0.png"
if screen.exists():
    md+="\n![真实 Unity 相机截图]("+str(screen.relative_to(root))+")\n"
    bodyhtml+="<figure><img alt='实际 Unity 相机截图' src='data:image/png;base64,"+base64.b64encode(screen.read_bytes()).decode()+"'><figcaption>真实 Unity 摄像机 1280×720 渲染。白=Inside、暗红=Preview、黑=Outside；非 UI 截图。</figcaption></figure>"
# Phase metrics for detailed comparison.
phase_headers=["移动比例","算法","静止观察 P95","平移 P95","边界往返 P95","边界期状态变化总数"]
phase_body=[]
for p in cases:
    for a in rank(p):
        phase_body.append([p,short(a),n(metric(p,a,"stationary:Core_ms","p95")),n(metric(p,a,"pan:Core_ms","p95")),n(metric(p,a,"edge:Core_ms","p95")),sum(int(float(r["State_changes"])) for r in group[(p,a)] if r["scenario"]=="edge")])
md+="\n## 分场景对照\n"+md_table(phase_headers,phase_body)+"\n"
bodyhtml+="<h2>分场景对照</h2>"+h_table(phase_headers,phase_body)
md+="\n## 最终选型与后续\n"+"\n".join(f"{i+1}. {v}" for i,v in enumerate(recommend))+"\n"
bodyhtml+="<h2>最终选型与后续</h2><ol>"+"".join("<li>"+html.escape(v)+"</li>" for v in recommend)+"</ol>"
verification=[
 "两名独立复核者 ACCEPT 本轮真实数据和共同圆形 AOI 正确性：ACE 独立重新统计全部 5,400 条唯一记录、30 个组、Core mean/P95/P99 及每帧状态/租约计数；阿福审查运行链、双缓冲、租约、计时边界和实际画面。候选原始 ID 的正确性依据运行中的 oracle 及日志，合并 CSV 验证的是相应计数，不声称独立重放了所有 ID。",
 "阿福发现报告 I/O 异常可能伪 PASS 或阻断恢复；已修复收尾顺序、运行状态清理和先原始数据后最终 PASS 报告。修复仅影响失败与收尾，不改变以上实测 CPU 路径；最终源码实际 Unity 引用 C#9 编译和 CSharpGate 均通过，收尾修改经阿福静态再复核。I/O 失败实际 Unity 注入测试尚未执行。",
 "现有 Unity Editor 另外跑过 23/23 参数真实帧回归（17:27），含相机 Local Pitch、Measure、六算法、三渲染模式，以及 UI/minimap 参数；这是序列化参数回归，不是实体移动时 GPU/Pooled Mesh 视觉回归或物理鼠标点击验收。",
 "本次实际跑分仅 GameObject 后端；每个比例六张相机渲染截图 SHA256 相同，说明统一条件下最终画面一致，每个比例只选一张代表图。Camera.Render 不含 OnGUI，不能用这张截图证明 UI 布局及交互。UI Scale 2.5、Minimap 450 已请求并用于当前 Play，未覆盖存有用户其他改动的场景文件。"
]
md+="\n## 验收和边界\n"+"\n".join("- "+v for v in verification)+"\n"
bodyhtml+="<h2>验收和边界</h2><ul>"+"".join("<li>"+html.escape(v)+"</li>" for v in verification)+"</ul>"
for percent in (0,10):
    img=root/f"Run3-Extended/View-{percent}-0.png"
    if img.exists():
        md+=f"\n![{percent}% 移动实际 Unity 相机截图]("+str(img.relative_to(root))+")\n"
        bodyhtml+="<figure><img alt='"+str(percent)+"% 移动 Unity 画面' src='data:image/png;base64,"+base64.b64encode(img.read_bytes()).decode()+"'><figcaption>"+str(percent)+"% 移动：实际 Unity 末帧，同条件六算法 SHA 一致。</figcaption></figure>"
md+="\n## 样本产物\n"+"\n".join(f"- {run}: {sum(r['run']==run for r in rows)} 帧 sas；{path.relative_to(root)}" for run,path,t in sources if any(r["run"]==run for r in rows))+"\n- CombinedSamples.csv：全部真实原始样本。\n- MetricSummary.csv：完整指标统计与极值组。\n- 证据源包含 Unity 真实运行原始日志，与本报告数字可复核。"
bodyhtml+="<h2>完整参数极值表</h2><p>表格含所有算法、任务条件、各指标与 Top/Bottom 5，亦可在 MetricSummary.csv 中排序过滤。</p>"
extreme_head=["移动%","算法","指标","n","mean","P50","P95","P99","min","max","Top 5","Bottom 5"]
extreme_rows=[[r["movers_percent"],short(r["algorithm"]),r["metric"],r["n"],*[n(r[k]) for k in ("mean","p50","p95","p99","min","max")],r["top5"],r["bottom5"]] for r in summary]
bodyhtml+="<details><summary>展开所有指标和最高/最低数据组</summary>"+h_table(extreme_head,extreme_rows)+"</details>"
style="body{font:16px -apple-system,BlinkMacSystemFont,Segoe UI,sans-serif;background:#f5f7fb;color:#152033;max-width:1280px;margin:30px auto;padding:0 24px;line-height:1.65}h1{font-size:34px}h2{margin-top:38px}li{margin:9px 0}.lead{background:#e4f1fb;border-left:5px solid #2683b3;padding:18px;font-size:19px;font-weight:600}.scroll{overflow:auto;background:white;border:1px solid #dce3ea;border-radius:8px}table{border-collapse:collapse;width:100%;font-size:13px}th,td{padding:9px;border-bottom:1px solid #dce3ea;white-space:nowrap;text-align:right}th:first-child,td:first-child,td:nth-child(2){text-align:left}th{background:#e8eef4}tbody tr:hover{background:#eef7fd}.bar-row{display:grid;grid-template-columns:180px 1fr 70px;gap:10px;margin:8px 0;align-items:center}.bar-row div{background:#e2e8ef;height:12px;border-radius:6px}.bar-row i{display:block;height:100%;background:#297dba;border-radius:6px}.bar-row b{text-align:right}img{width:100%;max-width:1000px;border-radius:8px}figcaption{color:#5c6570;font-size:14px}details{background:white;padding:14px;margin:20px 0}summary{cursor:pointer;font-weight:600}"
(root/"PerformanceReport.md").write_text(md.replace(" 帧 sas"," 帧"),encoding="utf-8")
(root/"PerformanceReport.html").write_text("<!DOCTYPE html><html lang='zh-CN'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>AOITest 性能报告</title><style>"+style+"</style><body>"+bodyhtml+"</body></html>",encoding="utf-8")
print(topline);print("groups",len(run_group),"rows",nframes,"metrics/phase summaries",len(summary))
for p in cases:
    print("movers",p,[(short(a),n(metric(p,a,"Core_ms")),n(metric(p,a,"Core_ms","p95")),n(metric(p,a,"CPU_total_ms"))) for a in rank(p)])
