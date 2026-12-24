"""Read-only ST-Z03 preparation. See README.md for the scope and trust boundary."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys


HERE = Path(__file__).resolve().parent
TESTS = HERE.parents[1]
WORLD = TESTS.parents[1]
ROOT = WORLD.parents[2]
BASE = "3a4d2e761777d3191e403203956816cfb38873a2"
PLAN = "58961d4003a9bab70dc1204694da64075326a2487398fd51f7133063c26f2ecc"
FISH = "fishmmo-timerwheel-1155a0dee2f9"
PRODUCT = "b4cda112ca62cb5e83cbd4c6b5ec5d2672766c4461e22ec38af0037f60688140"
SUITE = "dc5ef0e7cf079a3a6719e8355ee0a71f041d0fde5e06bcba80a944334db11ebd"
# Four source leaves from d6bf7b5610ed70ff6c24f1eb3844db4da5e9f9b7. No results in that commit.
CAMPAIGN = "f997fb508b6525daa8305c22c1da6379bb606faf517543c838e91c32c92729b3"
BLOCKED = "unbound: ST-T14 mixed rollback, A21 typed static precision, T04 X08/X07"

# Exact stdout footer, count and SHA-256 of sorted assertion IDs joined by LF.
# These are source-derived expectations, never run receipts.
TEXT = {
    "FinalStaticPublic": ("FINAL_STATIC_PUBLIC checks=66 failures=0", 66,
                          "d75d06a2bc0a8dbf22fb7d64dc3d8ae589cec0c8151117060985216569a97161"),
    "StaticExternalConsumer --post-z01": ("total=21", 21,
                                         "27eaf97c61527ab5cee9fa1a4cd5e373e3ddf2f8fa415a9c1821a775e11943cc"),
    "T04Z01PoolAtomic": ("Z01_POOL_ATOMIC unique=26 failed=0", 26,
                         "dce5ebb527fb423728f1d4f31d093468bd3dd62889166e06c25d2377101b43b5"),
    "T04X01Gaps": ("X01_GAPS checks=45 unique=45 failures=0", 45,
                   "1365a79f7751f76b03f21a561c577a3ab5852ba61bc6e97b34312e8da6520d34"),
}
Z02 = "StaticCombinedCampaign"
NEGATIVE = {
    Z02 + " --negative=fill-hole": (2, "frame.final.static.single"),
    Z02 + " --negative=drop-static": (1, "delta.A17.static"),
}


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def unique(pairs):
    result = dict(pairs)
    require(len(result) == len(pairs), "duplicate JSON field or run")
    return result


def load(data):
    def reject_number(value):
        raise ValueError(f"non-integer JSON number {value}")

    return json.loads(data, object_pairs_hook=unique, parse_float=reject_number, parse_constant=reject_number)


def tree(paths, expected, scope):
    """Check Git text identity and bind receipts to the actual checkout bytes as well."""
    canonical, raw = [], []
    for path in sorted(paths, key=lambda p: p.relative_to(ROOT).as_posix()):
        require(path.is_file() and path.resolve() == path, f"invalid {scope} leaf {path}")
        data = path.read_bytes()
        suffix = "  " + path.relative_to(ROOT).as_posix() + "\n"
        canonical.append(sha(data.replace(b"\r\n", b"\n")) + suffix)
        raw.append(sha(data) + suffix)
    require(sha("".join(canonical).encode()) == expected, f"stale {scope} ({len(raw)} leaves)")
    return sha("".join(raw).encode())


def files(directory, excluded):
    for path in directory.rglob("*"):
        if not excluded.intersection(path.relative_to(directory).parts) and path.is_file():
            yield path


def binding():
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    subprocess.run(["git", "merge-base", "--is-ancestor", BASE, head], cwd=ROOT, check=True)
    excluded = {"bin", "obj", "tests", "SelfTest", "DevSelfTest", "Probe",
                "Benchmarks", "CampaignRunner", "evidence"}
    product = [p for p in files(WORLD, excluded)
               if p.suffix.lower() in {".cs", ".csproj", ".props", ".targets"}
               or p.name.lower() in {"global.json", "nuget.config"}]
    product.extend([WORLD.parent / "GenericDeadlines-M1/Runtime/DeadlineContract.cs",
                    WORLD.parent / "OpenSourceDeadlineWheels/upstream/FishMMO/TimerWheel.cs"])
    for parent in (ROOT, WORLD.parent.parent, WORLD.parent, TESTS.parent, TESTS):
        product.extend(p for p in parent.iterdir() if p.name.lower() in {
            "global.json", "nuget.config", "directory.build.props", "directory.build.targets",
            "directory.packages.props"})
    suite = [p for key in TEXT for p in files(TESTS / key.split()[0], {"bin", "obj"})]
    return {"head": head, "productSha256": tree(product, PRODUCT, "product"),
            "suiteSha256": tree(suite, SUITE, "suite")}


def check_text(name, lines):
    footer, count, digest = TEXT[name]
    require(len(lines) > 1, f"{name}: missing or zero assertions")
    require(lines[-1] == footer and len(lines) == count + 1, f"{name}: result/count")
    require(all(line.startswith("PASS ") for line in lines[:-1]), f"{name}: failed assertion")
    ids = [line[5:] for line in lines[:-1]]
    require(len(set(ids)) == count and sha("\n".join(sorted(ids)).encode()) == digest,
            f"{name}: unknown, duplicate or missing assertion")


def identity(value, static=False):
    """The campaign uses a single WorldSession and disjoint handle/StaticKey layouts."""
    fields = ("SceneId", "LocalId", "SceneEpoch") if static else ("Slot", "Generation")
    require(type(value) is dict and set(value) == {"Owner", *fields}
            and value["Owner"] == {"WorldId": 49002, "SessionId": 7}
            and all(type(value[key]) is int for key in fields), "invalid typed identity")
    parts = tuple(value[key] for key in fields)
    require(parts[0] >= 0 and parts[-1] > 0, "invalid slot or generation")
    return parts


def stream(frame, kind, previous):
    """Reconcile both actual streams with the typed model and the emitted oracle deltas."""
    static = kind == "Static"
    member, field = ("statics", "Key") if static else ("dynamic", "Entity")
    current = {}
    # Scene B (two keys) is unloaded at frame 9 and re-imported at frame 10.
    count = (1 if frame["frame"] == 9 else 3) if static else 2
    for row in frame["model"]:
        observer = identity(row["observer"])
        states = row[member]
        require(type(states) is list and len(states) == count, "incomplete model")
        for state in states:
            pair = observer, identity(state["key"], static)
            zone = state["zone"]
            require(pair not in current and type(zone) is int and 1 <= zone <= 3, "invalid model state")
            current[pair] = zone

    # The initial snapshot is silent. A static identity absent on one side is NotFound (0).
    expected = {}
    if previous:
        for pair in previous.keys() | current.keys():
            old, new = previous.get(pair, 0), current.get(pair, 0)
            if old != new and (not static or max(old, new) >= 2):
                expected[pair] = old, new
    require(frame[kind.lower() + "Delta"] == len(expected), "delta count")
    for prefix in ("expected", "raw", "recorder"):
        events = frame[prefix + kind]
        require(type(events) is list and len(events) == len(expected), f"{prefix}{kind} count")
        seen = set()
        for event in events:
            require(set(event) == {"Observer", field, "OldZone", "NewZone", "Version"}
                    and all(type(event[key]) is int for key in ("Version", "OldZone", "NewZone"))
                    and event["Version"] == frame["version"], "untyped or stale transition")
            pair = identity(event["Observer"]), identity(event[field], static)
            require(pair not in seen and expected.get(pair) == (event["OldZone"], event["NewZone"]),
                    f"{prefix}{kind} duplicate or mismatch")
            seen.add(pair)
    return current, {observer for observer, _ in expected}


def check_campaign(name, lines):
    require(name == Z02 or name in NEGATIVE, "unknown campaign case")
    require(lines, "missing campaign output")
    rows = [load(line) for line in lines]
    summary = rows.pop()
    require(type(summary["assertions"]) is int and summary["assertions"] > 0, "zero assertions")
    negative = name in NEGATIVE
    require(summary["summary"] is True and summary["negativeApplied"] is negative
            and type(summary["failures"]) is int and summary["failures"] == int(negative),
            "wrong negative marker or outcome")
    if negative:
        frame, failure = NEGATIVE[name]
        require(len(rows) == frame + 1 and summary["error"] == failure, "wrong first failure")
        first = rows.pop()
        require(first["passed"] is False and type(first["frame"]) is int
                and first == {"label": failure, "frame": frame, "passed": False}, "wrong first failure")
    else:
        require(summary["assertions"] == 1915 and len(rows) == 17 and "error" not in summary,
                "incomplete ST-Z02")
    statics = dynamics = dual = 0
    old_static, old_dynamic = {}, {}
    for index, row in enumerate(rows):
        require(all(type(row[k]) is int for k in ("frame", "tick", "version", "staticDelta", "dynamicDelta"))
                and row["passed"] is True and row["frame"] == index and row["tick"] == index * 200
                and row["version"] == index + 1 and type(row["model"]) is list and len(row["model"]) == 2
                and len({identity(m["observer"]) for m in row["model"]}) == 2, "invalid campaign frame")
        old_static, static_observers = stream(row, "Static", old_static)
        old_dynamic, dynamic_observers = stream(row, "Dynamic", old_dynamic)
        dual += len(static_observers & dynamic_observers)
        statics += row["staticDelta"]
        dynamics += row["dynamicDelta"]
    totals = ("frames", "staticTransitions", "dynamicTransitions", "dualVersions")
    require(all(type(summary[k]) is int for k in totals)
            and tuple(summary[k] for k in totals) == (len(rows), statics, dynamics, dual), "campaign totals")
    if not negative:
        require((statics, dynamics, dual) == (31, 17, 12), "missing real dual-stream coverage")


def check_run(name, run, frozen):
    require(name in TEXT or name == Z02 or name in NEGATIVE, "unknown run")
    require(type(run) is dict and set(run) == set(frozen) | {"actualProviderId", "exitCode", "stdout", "stderr"},
            f"{name}: missing or unknown fields")
    for key, value in frozen.items():
        require(run[key] == value, f"{name}: stale {key}")
    require(run["actualProviderId"] == FISH, f"{name}: actual Fish provider required")
    require(type(run["exitCode"]) is int and run["exitCode"] == int(name in NEGATIVE)
            and run["stderr"] == "" and type(run["stdout"]) is str, f"{name}: execution failed")
    lines = run["stdout"].splitlines()
    if name in TEXT:
        check_text(name, lines)
    else:
        check_campaign(name, lines)


def verify(data, frozen):
    runs = load(data)
    require(type(runs) is dict and set(runs) == set(TEXT) | {Z02} | set(NEGATIVE),
            "missing or unknown runs")
    for name, run in runs.items():
        check_run(name, run, frozen)
    # No supplied label, boolean or historical receipt can unlock an unreviewed dependency.
    raise ValueError(BLOCKED)


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--card", required=True, choices=["ST-Z03"])
    parser.add_argument("--plan", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--evidence-sha256", required=True, help="independent capture digest")
    args = parser.parse_args()
    try:
        require(sha(args.plan.read_bytes()) == PLAN, "wrong V3 plan SHA-256")
        frozen = binding()
        frozen["campaignSha256"] = tree(files(TESTS / Z02, {"bin", "obj"}), CAMPAIGN, "Z02")
        data = args.evidence.read_bytes()
        require(sha(data) == args.evidence_sha256, "stale evidence SHA-256")
        verify(data, frozen)
    except (ValueError, OSError, subprocess.CalledProcessError, KeyError, TypeError) as error:
        print(f"REJECT ST-Z03: {error}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
