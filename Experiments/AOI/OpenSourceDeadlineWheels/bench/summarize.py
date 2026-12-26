import csv,pathlib,statistics
from collections import defaultdict
p=pathlib.Path(__file__).resolve().parents[1];groups=defaultdict(list)
for r in csv.DictReader((p/'raw/bench.csv').open()):groups[r['n'],r['profile'],r['arm']].append(r)
keys='arm_ms mutate_ms advance_ms p95Frame_ms p95Active_ms maxActive_ms coldCtor_bytes coldWarmup_bytes warmArm_bytes warmMutate_bytes warmAdvance_bytes gen0'.split()
with (p/'raw/median.csv').open('w') as out:
 w=csv.writer(out);w.writerow(['n','profile','arm']+keys)
 for k,g in groups.items():
  assert len(g)==4;w.writerow(list(k)+[round(statistics.median(float(r[c]) for r in g),6) for c in keys])
