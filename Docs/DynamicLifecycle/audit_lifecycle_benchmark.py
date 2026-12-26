#!/usr/bin/env python3
"""Independent offline verifier for AOITest lifecycle benchmark evidence."""
import argparse
import csv
import math
import re
from collections import Counter, defaultdict
from pathlib import Path
from statistics import mean

MASK = (1 << 64) - 1
OFFSET = 14695981039346656037
PRIME = 1099511628211

def check(condition, description):
    if not condition:
        raise ValueError(description)

def near(a, b):
    return math.isclose(a, b, rel_tol=2e-9, abs_tol=2e-8)

def main(directory):
    status = (directory / "Status.txt").read_text().strip()
    match = re.fullmatch(r"PASS (\S+) groups=36/36", status)
    check(match, f"Not complete: {status}")
    run_id = match.group(1)
    rows = list(csv.DictReader((directory / "Samples.csv").open()))
    events = list(csv.DictReader((directory / "Events.csv").open()))
    check(len(rows) == 36 * 120, f"Wrong sample count {len(rows)}")
    check(events, "Missing events")
    check(all(r["run_id"] == run_id for r in rows + events), "Run IDs differ")
    by_tick = defaultdict(list)
    for event in events:
        tick, slot = int(event["tick"]), int(event["slot"])
        check(-30 <= tick < 120 and 0 <= slot < 17689, "Out-of-range event")
        by_tick[tick].append(event)
    current = list(range(1, 17690))
    alive = [True] * len(current)
    max_id = len(current)
    per_tick = {}
    for tick in range(-30, 120):
        event_hash = OFFSET
        counts = Counter()
        last_slot = -1
        for e in by_tick[tick]:
            slot, old, new = map(int, (e["slot"], e["old_entity_id"], e["new_entity_id"]))
            check(slot > last_slot and current[slot] == old, f"Duplicate/out-of-order/stale ID {tick}/{slot}")
            last_slot = slot
            kind = e["event"]
            if kind == "death":
                check(alive[slot] and new == old, f"Incorrect death {tick}/{slot}")
                alive[slot] = False
            elif kind == "respawn":
                check(not alive[slot] and new == max_id + 1, f"Incorrect respawn {tick}/{slot}")
                max_id = new
                current[slot] = new
                alive[slot] = True
            else:
                raise ValueError(f"Unknown event {kind}")
            counts[kind] += 1
            for value in (slot, old, new, 1 if alive[slot] else 0):
                event_hash = ((event_hash ^ value) * PRIME) & MASK
        per_tick[tick] = (counts["death"], counts["respawn"], sum(alive), f"{event_hash:016X}")
    groups = defaultdict(list)
    for r in rows:
        tick = int(r["tick"])
        key = r["mode"], int(r["movers_percent"]), r["algorithm"]
        check(0 <= tick < 120 and key[0] in ("batch", "staged") and key[1] in (0, 10, 100), "Bad group/tick")
        expect = per_tick[tick]
        observed = int(r["removed"]), int(r["respawned"]), int(r["alive"]), r["event_hash"]
        check(observed == expect, f"Event replay mismatch {key}/{tick}: {observed} != {expect}")
        check(r["oracle"] == "PASS", f"Oracle failed {key}/{tick}")
        check(int(r["events"]) == expect[0] + expect[1], "Event total inconsistent")
        check(int(r["inside"]) + int(r["preview"]) + int(r["outside"]) == int(r["active_leases"]), "Zone total inconsistent")
        check(0 <= int(r["active_leases"]) <= expect[2], "Lease count invalid")
        parts = [float(r[x]) for x in ("index_total_ms", "query_ms", "mark_ms", "classify_ms")]
        check(all(math.isfinite(x) and x >= 0 for x in parts), "Bad timing")
        check(near(sum(parts), float(r["core_ms"])), f"Core sum mismatch {key}/{tick}")
        if key[0] == "batch":
            check(r["remove_ms"] == "NA" and r["register_ms"] == "NA", "Batch separate costs not NA")
            check(near(float(r["update_ms"]), parts[0]), "Batch index sum mismatch")
        else:
            check(near(sum(float(r[x]) for x in ("remove_ms", "register_ms", "update_ms")), parts[0]), "Staged index sum mismatch")
        groups[key].append(r)
    check(len(groups) == 36 and len({k[2] for k in groups}) == 6, "Missing groups")
    for key, entries in sorted(groups.items()):
        check(sorted(int(r["tick"]) for r in entries) == list(range(120)), f"Missing/duplicate tick {key}")
        values = sorted(float(r["core_ms"]) for r in entries)
        print(*key, "n=120", f"mean={mean(values):.5f}", f"P95={values[113]:.5f}", f"P99={values[118]:.5f}")
    # Every algorithm and mode should observe equal logical results for the same movement percentage/tick.
    per_scene = defaultdict(set)
    for r in rows:
        per_scene[(r["movers_percent"], r["tick"])].add(tuple(r[x] for x in ("candidates", "inside", "preview", "outside", "active_leases", "rents", "returns")))
    check(all(len(v) == 1 for v in per_scene.values()), "Cross-adapter logical counts differ")
    print(f"PASS: {len(rows)} samples, {len(events)} replayed events, 36 groups, run {run_id}. No new Unity/renderer execution; oracle result only cross-checked against existing logs.")

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    main(args.directory)
