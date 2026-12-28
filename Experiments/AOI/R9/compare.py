"""Compare R8 Deferred and R9 SafeWindow. Never time the diagnostic build."""
import csv

import math
import os
from pathlib import Path
from statistics import mean
import subprocess
import tempfile


root = Path(__file__).resolve().parent
out = Path(tempfile.mkdtemp(prefix="results-", dir=root))
sdk = Path(os.environ["DOTNET_ROOT"])
cpu = min(os.sched_getaffinity(0))
env = dict(os.environ, DOTNET_ROOT=str(sdk), DOTNET_CLI_HOME=str(out),
           DOTNET_TieredCompilation="0", DOTNET_CLI_TELEMETRY_OPTOUT="1",
           DOTNET_NOLOGO="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
dll = "Pair.dll"


def invoke(*args, strategy=None):
    command = [str(sdk / "dotnet"), *map(str, args)]
    settings = env.copy()
    if strategy:
        settings["AOI_PAIR_STRATEGY"] = strategy
        command = ["taskset", "-c", str(cpu), *command]
    subprocess.run(command, env=settings, cwd=root, check=True)


def rows(stream, repeat):
    data = list(csv.DictReader(stream))
    if len(data) != 240:
        raise ValueError(f"repeat {repeat}: expected 240 rows")
    for tick, row in enumerate(data, 60):
        key = tuple(int(row[x]) for x in ("repeat", "tick", "n", "mode", "window_ms"))
        if key != (repeat, tick, 17689, 2, 200) or not row["trace"]:
            raise ValueError(f"unexpected sample {key}")
    return data


def main():
    print("R9 SafeWindow vs R8 Deferred", out, "CPU", cpu, flush=True)
    refs = []
    for repeat in range(2):
        with (root.parent / "R5" / f"d{repeat}.csv").open(encoding="utf-8-sig") as stream:
            refs.append(rows(stream, repeat))
    invoke("build", "LocalReplay/Pair.csproj", "-c", "Release", "-o", out,
           "-p:NuGetAudit=false", "-p:RestoreSources=" + str(out))
    samples = {"SafeWindow": [], "Deferred": []}
    for repeat, order in enumerate((("SafeWindow", "Deferred"), ("Deferred", "SafeWindow"))):
        for strategy in order:
            path = out / f"{strategy}-{repeat}.csv"
            invoke(out / dll, path, repeat, 200, "authoritative", 17689, 2, strategy=strategy)
            with path.open(encoding="utf-8-sig") as stream:
                data = rows(stream, repeat)
            for row, ref in zip(data, refs[repeat]):
                for field in ("trace", "main_truth", "remote_truth", "server_packets", "event_count"):
                    if row[field] != ref[field]:
                        raise ValueError(f"{strategy} repeat {repeat} tick {row['tick']} {field} mismatch")
            samples[strategy].extend(data)
    for left, right in zip(*samples.values()):
        for field in ("state", "main_inside", "remote_inside", "main_preview", "remote_preview", "rejected"):
            if left[field] != right[field]:
                raise ValueError(f"{field} differs at {left['repeat']}/{left['tick']}")
    # Coarse candidate membership may change. Each observer is verified by the C# oracle.
    print("Input and truth checks passed. Timings use fresh full_ms only.")
    for name, data in samples.items():
        for group, subset in (("all", data), ("sync", [r for r in data if int(r["tick"]) % 3 == 0])):
            print(name, group, {k: sum(int(r[k]) for r in subset) for k in
                                ("prefix_skips", "full_contains", "spatial_enqueues", "bucket_add", "bucket_remove")})
            times = sorted(float(r["full_ms"]) for r in subset)
            if any(not math.isfinite(t) or t < 0 for t in times):
                raise ValueError("invalid timing")
            print(name, group, len(times), "mean_ms", mean(times), "P95_ms",
                  times[math.ceil(.95 * len(times)) - 1], "reindexed", sum(int(r["reindexed"]) for r in subset))


if __name__ == "__main__":
    main()
