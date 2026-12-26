"""Recompute evidence without invoking the SDK."""
import csv
import math
import statistics
from pathlib import Path

base = Path(__file__).resolve().parent
runs = {"Deferred": [], "SafeWindow": []}
for repeat in range(2):
    with (base.parent / "R5" / f"d{repeat}.csv").open(encoding="utf-8-sig") as source:
        ref = list(csv.DictReader(source))
    for strategy, rows in runs.items():
        with (base / "Evidence" / f"{strategy}-{repeat}.csv").open(encoding="utf-8-sig") as source:
            data = list(csv.DictReader(source))
        if len(data) != 240 or len(ref) != 240:
            raise ValueError("incomplete")
        for tick, (r, expected) in enumerate(zip(data, ref), 60):
            if (int(r["tick"]), int(r["repeat"])) != (tick, repeat):
                raise ValueError("sample order")
            for field in ("trace", "n", "mode", "window_ms", "server_packets", "main_truth", "remote_truth"):
                if r[field] != expected[field]:
                    raise ValueError((tick, field))
        rows.extend(data)

for field in ("trace", "state", "rejected", "main_truth", "remote_truth", "reindexed", "bucket_add", "bucket_remove"):
    print(field, "mismatched frames", sum(a[field] != b[field] for a, b in zip(*runs.values())))
for name, rows in runs.items():
    for group, samples in (("all", rows), ("sync", rows[::3]), ("interpolation", [r for r in rows if int(r["tick"]) % 3])):
        for sub in (samples, samples[:len(samples)//2], samples[len(samples)//2:]):
            times = sorted(float(r["full_ms"]) for r in sub)
            print(name, group, len(sub), "mean_ms", round(statistics.mean(times), 6),
                  "p95_ms", times[math.ceil(len(times)*.95)-1])
        for key in ("prefix_skips","certified_enqueue_skips","full_contains","spatial_enqueues","reindexed","bucket_add","bucket_remove","rejected"):
            print(key, sum(int(r[key]) for r in samples))
