from pathlib import Path
from statistics import mean
from math import ceil
import csv

def read(path):
    with path.open(encoding="utf-8-sig") as f:
        samples=list(csv.DictReader(f))
    if len(samples)!=240 or [int(r["tick"]) for r in samples]!=list(range(60,300)):
        raise ValueError("Incomplete "+str(path))
    return samples

def compare(path, expected):
    samples=read(path)
    keys=[k for k in expected[0] if k!="bytes" and not k.endswith("_ms")]
    # v2 uses a different name for the historical *logical coverage* quantity.
    # All old physical inputs, published outputs, truth and unchanged diagnostics still compare.
    v2="TotalT200NominalCoveredMembers" in samples[0]
    for row,reference in zip(samples,expected):
        if v2:
            require=lambda k: int(row[k])
            real=require("TotalT200MemberChecks")
            keys_read=require("TotalKeys")
            proof=require("TotalObserverRectangleProofPasses")
            classified=require("obs_classified")
            if not (real==keys_read==0
                    and require("TotalT200NominalCoveredMembers")>=require("TotalT200RectangleProofPasses")>=0
                    and require("TotalObserverNominalCoveredMembers")>=proof>=classified>=0
                    and require("TotalRectCalls")>=proof
                    and classified==require("TotalFull")+require("TotalOut")
                    and require("obs_exact")==classified+require("obs_body_reads")):
                raise ValueError((str(path),row["tick"],"invalid actual/logical/observer counters"))
        for k in keys:
            field="TotalT200NominalCoveredMembers" if v2 and k=="TotalT200MemberChecks" else k
            if row[field]!=reference[k]:
                raise ValueError((str(path),k,row["tick"],row[k],reference[k]))
    print("Verified",path.name,len(samples),"frames",len(keys),"columns", "(70 verbatim + 1 named logical-work crosswalk and real-operation gates)" if v2 else "(historical schema)",flush=True)
    return samples

def summarize(label,samples):
    for part in ["all","ordinary","renew"]:
        rows=[r for r in samples if part=="all" or (int(r["command_count"])>0)==(part=="renew")]
        data={"arm":label,"group":part,"frames":len(rows)}
        for k in ["full_ms","begin_ms","samples_ms","flush_ms","command_ms","seal_ms","query_ms","bytes",
                  "TotalActualBodyWrites","TotalSampleBoxes","TotalCenterWrites","TotalRectCalls","TotalFull",
                  "TotalOut","TotalKeys","TotalSpatialReindexes","TotalT200PlanBuilds","TotalT200BodyQueues",
                  "TotalT200MemberChecks","TotalT200IssueRange","TotalT200MemberCacheHits","TotalObserverCacheHits",
                  "TotalObserverNominalCoveredMembers","TotalObserverRectangleProofPasses","TotalT200NominalCoveredMembers","TotalT200RectangleProofPasses",
                  "obs_exact","obs_body_reads","obs_classified"]:
            vals=sorted(float(x.get(k,0)) for x in rows)
            data[k+"_mean"]=mean(vals)
            data[k+"_p95"]=vals[ceil(.95*len(vals))-1]
        for k,denom in [("samples","samples"),("command","command_count")]:
            calls=sum(int(r[denom]) for r in rows)
            data[k+"_calls"]=calls
            data[k+"_ns_per_call"]=sum(float(r[k+"_ms"]) for r in rows)*1e6/calls if calls else ""
        yield data

def write(path,rows):
    with path.open("w",newline="") as f:
        w=csv.DictWriter(f,fieldnames=list(rows[0]))
        w.writeheader()
        w.writerows(rows)
