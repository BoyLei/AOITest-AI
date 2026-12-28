"""ST-Z03 final evidence binding. Read only; actually invokes the companion X08 gate."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys

BASE = "1d890663832b201f23b716361b95e4a0ea1bf3bb"
BASE_TREE = "bb4777895d86805359cb01557b69e1d0ece2fc0d"
TARGET = "2eaf3451180c50e2f0629250fdf136d9eb2eb6ad"
TARGET_TREE = "9aac0e36ee02de6f452ee3fbbc5ac65d9e48af23"
X08_GATE_SHA = "e5e54a9ba673c76c69bc94d9ae5650facc4c19dbc779a3a08f8801bcc6d9accc"
PLAN = "58961d4003a9bab70dc1204694da64075326a2487398fd51f7133063c26f2ecc"
T04_PLAN = "efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726"
V2 = "402c3f07c1b124c0ba736292396784f253fcd4f81c0a044d8b6e6996feae3332"
V3 = "482bffbafc0667667287a9f5d600876a1812924ebdc1f7a41926bb3bc8db1a14"
V4 = "7323a3334a02974f9250db6b0271010e7ddd621735cdcf96d45513c76f6bb395"
CORE = "70179b811d3db2172e206affc86503f74dc62de830722557c1f3f51b15b00455"
OLD_Z02 = "d6bf7b5610ed70ff6c24f1eb3844db4da5e9f9b7"
OLD_Z02_SOURCES = "f997fb508b6525daa8305c22c1da6379bb606faf517543c838e91c32c92729b3"
WORLD = "Experiments/AOI/WorldSpatialV1/"
FISH = "fishmmo-timerwheel-1155a0dee2f9"
REQUIRED_X08 = {
  "A23.author.normal", "A23.independent.normal", "A21.world.final3a",
  "A21.observer.final3a", "A21.Geometry.independent", "A21.Motion.independent",
  "A24.independent.final.windows", "A23.R0.final.mac", "T04.DensePose63.author",
  "X01.gaps45.final3a", "G06.precision68.final3a", "T14.Late16.independent",
  "T05.T11.Quiet8.independent", "Z01.pool.atomic26.independent", "X07.candidate",
}
# Exact original rejection/stream parser adapted from the 6d4392d preparation.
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




def read_json(path):
    return json.loads(path.read_bytes(), object_pairs_hook=unique)


def checked_file(path, digest, size=None):
    data = path.read_bytes()
    require(sha(data) == digest and (size is None or len(data) == size), f"wrong bytes: {path.name}")
    return data


def artifact(root, entry):
    path = root / entry["path"]
    require(path.resolve().is_relative_to(root.resolve()), "evidence path escapes root")
    return checked_file(path, entry["sha256"], entry["bytes"])


def git(repo, *args):
    return subprocess.check_output(["git", "-C", str(repo), *args], stderr=subprocess.PIPE)


def source_sha(repo, commit, path):
    return sha(git(repo, "show", f"{commit}:{path}"))


def manifest_pairs(data):
    rows = {}
    for line in data.decode().splitlines():
        digest, path = line.split("  ", 1)
        require(re.fullmatch("[0-9a-f]{64}", digest) and path not in rows, "malformed or duplicate source")
        rows[path] = digest
    require(rows, "empty source binding")
    return rows


def normalized_test_path(path):
    if path.startswith(WORLD):
        return path
    marker = "tests/Independent/"
    require(marker in path, "unknown fixture root")
    return WORLD + path[path.index(marker):]


def bind_target(repo, evidence):
    require(git(repo, "rev-parse", BASE + "^{tree}").decode().strip() == BASE_TREE, "wrong accepted tree")
    subprocess.run(["git", "-C", str(repo), "merge-base", "--is-ancestor", TARGET, "HEAD"], check=True,
                   capture_output=True)
    require(git(repo, "rev-parse", TARGET + "^{tree}").decode().strip() == TARGET_TREE, "wrong final target tree")
    v2 = json.loads(checked_file(evidence / "manifest-v2.json", V2), object_pairs_hook=unique)
    v3 = json.loads(checked_file(evidence / "accepted-commit-delta-v3.json", V3), object_pairs_hook=unique)
    core = manifest_pairs(checked_file(evidence / "final-product-156.sha256", CORE))
    require(len(core) == 156 and v3["newAcceptedCommit"] == BASE and v3["newAcceptedTree"] == BASE_TREE
            and v3["previousManifestV2SHA256"] == V2 and v2["productManifest"]["sha256"] == CORE,
            "wrong evidence target")
    delta = {row["path"]: row["sha256"] for row in v3["acceptedFixtureBindings"]}
    require(len(delta) == 8, "wrong accepted fixture delta")
    for path, digest in {**core, **delta}.items():
        require(source_sha(repo, BASE, path) == digest, f"accepted executed source mismatch {path}")
        target_digest = source_sha(repo, TARGET, path)
        require((path not in delta or target_digest == digest)
                and sha((repo / path).read_bytes().replace(b"\r\n", b"\n")) == target_digest,
                f"target product/fixture mismatch {path}")
    cases = {row["id"]: row for row in v2["cases"]}
    require(len(cases) == len(v2["cases"]), "duplicate common case")
    return cases, core, delta


def bound_case(evidence, cases, case_id, count, *, product=True):
    case = cases[case_id]
    require(case["checks"] == count and type(case["runExit"]) is int and case["runExit"] == 0, f"{case_id}: not executed")
    require(case["provider"] in ("FishMMO", FISH), f"{case_id}: wrong provider")
    if product:
        require(case["status"] == "EXECUTED_SOURCE_EXACT", f"{case_id}: stale or pending")
        src = case["sourceBinding"]
        require(src["actualCount"] == 156 and src["manifest"]["sha256"] == CORE
                and sha(artifact(evidence, src["manifest"])) == CORE, f"{case_id}: wrong source closure")
    data = {}
    for entry in case["rawArtifacts"]:
        name = Path(entry["path"]).name
        require(name not in data, f"{case_id}: duplicate artifact name")
        data[name] = artifact(evidence, entry)
    require(data, f"{case_id}: missing receipts")
    return case, data


def bind_fixture(repo, evidence, case, old_commit=BASE):
    original = case["testSourceBinding"]
    pairs = manifest_pairs(artifact(evidence, original["manifest"]))
    require(len(pairs) == original["actualCount"], "fixture source manifest count")
    for path, digest in pairs.items():
        path = normalized_test_path(path)
        require(source_sha(repo, old_commit, path) == digest, f"stale fixture {path}")
        if old_commit == BASE:
            require(sha((repo / path).read_bytes().replace(b"\r\n", b"\n")) == digest, f"dirty fixture {path}")
    return pairs


def check_exit(data, filename, expected=0):
    require(data[filename].strip() == str(expected).encode(), f"{filename}: wrong actual exit")


def check_rows(data, count, names):
    rows = [load(line) for line in data.decode().splitlines()]
    summary = rows.pop()
    require(summary == {"summary": True, "assertions": count, "failures": 0}, "wrong JSONL summary")
    labels = [item["label"] for item in rows if item.get("passed") is True]
    require(len(labels) == count and len(set(labels)) == count and set(names) <= set(labels)
            and not any(item.get("passed") is False for item in rows), "missing precise assertions")
    return rows


def check_static(evidence, repo, cases, fixture, verified, pending):
    # Public typed consumer and A17 two-stream real observation, frozen original IDs.
    for id_, title, count, output, exit_name in (
        ("A17.dual.external", "StaticExternalConsumer --post-z01", 21, "final-post.out", "final-post.exit"),
        ("Z01.public.pool.independent", "FinalStaticPublic", 66, "run.log", "run.exit"),
        ("Z01.pool.atomic26.independent", "T04Z01PoolAtomic", 26, "run-v3.stdout", "run-v3.exit"),
    ):
        try:
            case, data = bound_case(evidence, cases, id_, count)
            bind_fixture(repo, evidence, case)
            check_exit(data, exit_name)
            check_text(title, data[output].decode().splitlines())
            verified.append(id_)
        except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
            pending.append(f"{id_}: {error}")

    # Exact previous execution on the 156-core and original d6bf fixture. The accepted
    # main program changed only a partial class/mode branch; do not relabel old output.
    id_ = "Z02.static.dynamic.oracle"
    try:
        case, data = bound_case(evidence, cases, id_, 1915)
        require(case["testSourceBinding"]["manifest"]["sha256"] == OLD_Z02_SOURCES, "wrong original Z02")
        bind_fixture(repo, evidence, case, OLD_Z02)
        require(data["remote-commit.txt"].decode().splitlines()[0] == OLD_Z02, "wrong original fixture commit")
        for name, file, code in ((Z02, "run-final", 0), (Z02 + " --negative=fill-hole", "negative-fill-hole", 1),
                                 (Z02 + " --negative=drop-static", "negative-drop-static", 1)):
            check_exit(data, file + ".exit", code)
            check_campaign(name, data[file + ".jsonl"].decode().splitlines())
        verified.append(id_)
    except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
        pending.append(f"{id_}: {error}")

    # Real late T14 independently executed unchanged frozen Author fixture; same source
    # also gives G03's wrong-grid/no-guarantee/no-read and correct legacy forwarding.
    try:
        require(fixture is not None, "original Author fixture directory absent")
        checked_file(fixture / "Program.cs", "5f30113c3bd666ceb11739f905321f8743299a02700370fb6fb98f98d118face")
        checked_file(fixture / "Author.csproj", "71d7aeeced9440afc59104e00fd7b5dd3aa49c4c52ea25e235be5caccc777912")
        _, data = bound_case(evidence, cases, "T14.Late16.independent", 16)
        check_exit(data, "run.exit")
        rows = check_rows(data["run.jsonl"], 16, [
            "T14.real-static+cache+wheel-writes-seen", "T14.old-views-versions-no-notify",
            "T14.original-physical-tickets", "T14.previous-static-cache-actual-hits",
            "T14.real-retry-same-target-input", "T14.retry-final-single-world-version",
            "S04S05.only-actual-unchanged-due-processed", "S04.same-tick-no-repeat"])
        require(sum(r.get("diagnostic") == "late error" and r.get("reached") == 1 and r.get("sawInstalled") is True
                    for r in rows) == 1, "real late hook missing")
        verified.append("T14.Late16.independent")
        _, main = bound_case(evidence, cases, "Z01.host.main", 22)
        check_exit(main, "final-main.exit")
        check_rows(main["final-main.jsonl"], 22, ["G03.legacy-explicit-guarantee", "G02.real-raw-forward",
                                                 "G02.other-width-mismatch-no-read"])
        verified.extend(["Z01.host.main", "ST-G03.actual-legacy"])
    except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
        pending.append(f"ST-G03/T14: {error}")


def check_external(evidence, cases, root, verified, pending):
    id_ = "Z01.host.external"
    try:
        folder = root / "Qiangzi-cloud-Z01-evidence/External"
        checked_file(folder / "SnapshotCases.cs", "341b316f0d56a8b8ed40650a144e505bce8a948d34d968088f93067bd5d4dd8c")
        checked_file(folder / "External.csproj", "1c725c1f7911f36c8621cb8456201abb45c4f9ccfd1b6c6164af25b0ac01eee8")
        _, data = bound_case(evidence, cases, id_, 9)
        check_exit(data, "final-external.exit")
        rows = [load(line) for line in data["final-external.jsonl"].decode().splitlines()]
        require(rows[-2:] == [{"externalSummary": True, "assertions": 9, "failures": 0},
                              {"summary": True, "assertions": 0, "failures": 0}], "external actual summary")
        expected = {"Z01.nonfriend.interface", "Z01.first-public-query", "Z01.valid-real-key",
                    "Z01.public-visible-precise-bulk", "Z01.public-event-commit",
                    "Z01.current-snapshot-survives-remove-and-add", "Z01.actual-next-batch-reuses-safe-buffer",
                    "Z01.subscriber-empty-still-releases", "Z01.final-next-empty-tick"}
        require(len(rows) == 11 and {r["label"] for r in rows[:-2]} == expected
                and all(r["passed"] is True for r in rows[:-2]), "external actual unique assertions")
        verified.append(id_)
    except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
        pending.append(f"{id_}: {error}")


def check_precision(data, negative=False):
    rows = [json.loads(line, object_pairs_hook=unique) for line in data.decode().splitlines()]
    last = rows.pop()
    require(last["summary"] is True and type(last["assertions"]) is int and type(last["precisionProbes"]) is int
            and type(last["failures"]) is int, "typed precision malformed summary")
    if negative:
        failure = rows.pop()
        require(last == {"summary": True, "assertions": 39, "precisionProbes": 4, "failures": 1,
                         "error": "L.concave.hole.geometry"} and failure["passed"] is False
                and failure["label"] == "L.concave.hole.geometry", "wrong typed negative")
    else:
        require(last == {"summary": True, "assertions": 177, "precisionProbes": 23, "failures": 0}, "wrong typed summary")
    require(len(rows) == last["precisionProbes"] and len({r["label"] for r in rows}) == len(rows), "missing probe labels")
    hits = misses = rejects = 0
    for row in rows:
        require(row["passed"] is True, "failed typed probe")
        a, e = row["actual"], row["expected"]
        res = a["Result"]
        require(a["Evaluated"] is e["evaluated"] and a["CoarseState"] == e["coarse"]
                and res["BodyBuilt"] is False and a["DynamicBodyBuildCount"] == 0
                and a["DynamicPrecisionBodyBuildCount"] == 0, "typed scope/body mismatch")
        if a["Evaluated"]:
            require(res["IsVisible"] is e["visible"] and res["FromCache"] is e["hit"]
                    and res["Decision"] == e["decision"], "typed exact/cache mismatch")
            hits += int(e["hit"])
            misses += int(not e["hit"])
        else:
            rejects += 1
        require(a["CacheHits"] == hits and a["CacheMisses"] == misses, "typed counters mismatch")
    if not negative:
        a = rows[-1]["actual"]
        require((hits, misses, rejects, a["CacheInvalidations"], a["CachedResultCount"]) == (5, 14, 4, 10, 4)
                and {"L.concave.hole", "precision.fresh.epoch.same.view.version",
                     "precision.new.observer.no.old.cache"} <= {r["label"] for r in rows}, "typed coverage mismatch")


def check_typed(evidence, repo, cases, core, delta, verified, pending):
    id_ = "Z02.typed.precision177.candidate"
    try:
        case, data = bound_case(evidence, cases, id_, 177, product=False)
        require(case["status"] == "CURRENT_CORE_EXACT_FIXTURE_BRANCH_FROZEN_INDEPENDENT_PENDING",
                "unexpected original typed record")
        pairs = manifest_pairs(artifact(evidence, case["sourceBinding"]["manifest"]))
        require(len(pairs) == 6 and all(delta.get(path) == digest for path, digest in pairs.items()),
                "typed support not accepted")
        lines = data["no-core-rebind.log"].decode().splitlines()
        require(len(lines) == 156 and set(lines) == {path + ": OK" for path in core}, "missing typed core evidence")
        check_exit(data, "precision-v1.exit")
        check_exit(data, "precision-negative-hole.exit", 1)
        check_precision(data["precision-v1.jsonl"])
        check_precision(data["precision-negative-hole.jsonl"], True)
        verified.append("Z02.typed.precision177.author-bound")
    except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
        pending.append(f"{id_}: {error}")


def check_independent_precision(repo, evidence, root, core, delta, verified, pending):
    if root is None:
        pending.append("Z02.typed.independent: original Windows receipt directory absent")
        return
    try:
        v4 = json.loads(checked_file(evidence / "windows-x07-evidence-delta-v4.json", V4), object_pairs_hook=unique)
        require(v4["currentAccepted"] == BASE and v4["core156ManifestSha256"] == CORE
                and v4["baseV2"]["sha256"] == V2 and v4["acceptedDeltaV3"]["sha256"] == V3, "wrong shared V4 target")
        rec = next(r for r in v4["replacementRecords"] if r["id"] == "Z02.typed.precision177.independent.windows")
        require(rec["status"] == "LOCAL_RAW_BYTE_VERIFIED_INDEPENDENT_EXECUTED_CORE_GIT_EXACT_CRLF_ONLY", "not independent")
        entries = rec["rawArtifacts"]["entries"]
        require(len(entries) == 38 and len({Path(e["sharedWorkspaceRelative"]).name for e in entries}) == 38, "missing V4 raw")
        for entry in entries:
            checked_file(root / Path(entry["sharedWorkspaceRelative"]).name, entry["sha256"], entry["bytes"])
        raw = checked_file(root / "SHA256SUMS.txt",
                           "c83994e671e6e1d5140a20fbb811e78695dae11f87c96023de7592ddee7940a8")
        pins = manifest_pairs(raw)
        require(len(pins) == 37 and all("/" not in name and "\\" not in name for name in pins),
                "wrong Windows typed original manifest")
        for name, digest in pins.items():
            checked_file(root / name, digest)
        receipt = read_json(root / "receipt.json")
        r = receipt["git"]
        require(receipt["verdict"] == "PASS" and r["candidate"] == "f63befb7eec0b4e90f546166a81154ae8f973a1c"
                and r["tree"] == "0041a90681d7f2ec3a239a253e3162958a8bc972"
                and r["patch_sha256"] == "d3686b6238a2baf275ef9f8cbb950f74e24b2b58d98d7368bb2675f9e7933dcc",
                "foreign independent typed capture")
        rows = read_json(root / "pre.files.json")
        require(rows == read_json(root / "built.files.json") == read_json(root / "post.files.json"), "typed sources changed")
        actual = {row["path"]: row for row in rows}
        require(len(rows) == len(actual) == 181 and {p for p, row in actual.items() if row["core156"]} == set(core),
                "missing Windows typed closure")
        # Physically captured f63 had a different commit lineage; bind all 181 actual
        # Git-normalized source bytes to 1d, and retain its distinct Windows raw/DLL identities.
        for source, row in actual.items():
            require(row["git_sha256"] == row["normalized_sha256"] == source_sha(repo, BASE, source),
                    f"typed source differs {source}")
        require(all(actual[path]["normalized_sha256"] == digest for path, digest in core.items()),
                "foreign typed core")
        require(sum(actual.get(p, {}).get("normalized_sha256") == d for p, d in delta.items()) == 6,
                "typed accepted six fixture leaves absent")
        pre = read_json(root / "producer.before.json")
        require(pre == read_json(root / "producer.after.json") and len(pre) == 26, "typed producer changed")
        producers = {row["name"]: row["producer"]["sha256"] for row in pre}
        require(len(producers) == 26 and all(producers[row["name"]] == row["runner_copy"]["sha256"] for row in pre),
                "typed runner producer differs")
        pdb = read_json(root / "producer.source-checks.json")
        checks = [e for p in pdb for e in p["raw_source_sha256_found"]]
        require(len(pdb) == 26 and len(checks) == 148
                and all(actual[e["source"]]["actual_sha256"] == e["sha256"] for e in checks),
                "typed PDB source checksum missing")
        loader = read_json(root / "loaded.json")
        loaded = [row for row in loader["modules"] if row["category"] == "project"]
        names = {row["il_path"].split("\\")[-1]: row["file"]["sha256"] for row in loaded}
        require(len(loaded) == len(names) == 24 and all(producers[name] == digest for name, digest in names.items())
                and {"WorldSpatial.A11.dll", "WorldSpatial.A16.dll", "WorldSpatial.A21.dll", "WorldSpatial.A24.dll",
                     "WorldSpatial.Independent.StaticCombinedCampaign.dll"} <= set(names)
                and sha((root / "precision.loader.nettrace").read_bytes()) == loader["trace_sha256"]
                and sha((root / "precision.host.trace").read_bytes()) == loader["host_trace_sha256"],
                "actual Windows typed loaded DLL/trace mismatch")
        data = {name: (root / name).read_bytes() for name in ("precision.stdout", "precision.stderr", "precision.exit.txt", "build.exit.txt")}
        check_exit(data, "precision.exit.txt")
        check_exit(data, "build.exit.txt")
        require(not data["precision.stderr"] and receipt["precision"]["stdout"]["sha256"] == sha(data["precision.stdout"])
                and receipt["precision"]["exit"] == 0 and loader["pid"] == receipt["precision"]["pid"],
                "typed run output/exit/loader PID mismatch")
        check_precision(data["precision.stdout"])
        verified.append("Z02.typed.precision177.independent")
    except (ValueError, KeyError, OSError, TypeError, subprocess.CalledProcessError) as error:
        pending.append(f"Z02.typed.independent: {error}")


def check_m05(repo, root, verified, pending):
    if root is None:
        pending.append("ST-M05: original independent conflict/abort receipt directory absent")
        return
    try:
        checked_file(root / "core156.sha256", CORE)
        fixture = manifest_pairs(checked_file(root / "test-source.sha256",
                                 "11dfad32b1fb699b6c0922c2a6ce10ba43840066ffc440bdd6d3e7d308b32d64"))
        prefix = WORLD + "tests/Independent/StaticM05PendingAbort/"
        require(set(fixture) == {prefix + "Program.cs", prefix + "Independent.csproj"}, "wrong M05 fixture")
        for path, digest in fixture.items():
            target = repo / path
            if TARGET != BASE:
                require(source_sha(repo, TARGET, path) == digest, "M05 not in final target")
            elif not target.is_file():
                target = root.parent / "repo" / path
            require(sha(target.read_bytes().replace(b"\r\n", b"\n")) == digest, "stale M05 exact fixture")
        actual = checked_file(root / "run.stdout.jsonl", "267a03ee2c975056f9fe127b1d5756ddbf3cbb75f52503f6fc24a5813207c39e")
        require((root / "build.exit").read_bytes().strip() == b"0"
                and (root / "run.exit").read_bytes().strip() == b"0"
                and not (root / "run.stderr").read_bytes(), "M05 actual exits")
        rows = [load(line) for line in actual.decode().splitlines()]
        expected = {
            "M05.seed": (0, 1, 1, 0, 1, 1), "M05.accept.pending": (0, 1, 1, 1, 1, 1),
            "M05.conflict.preserve.pending": (0, 1, 1, 1, 1, 1),
            "M05.conflict.staged.original": (0, 1, 1, 1, 1, 1),
            "M05.invalid.preserve.pending": (0, 1, 1, 1, 1, 1),
            "M05.prior.pending.committed": (1, 2, 2, 0, 2, 2),
            "M05.abort.staged.reload": (1, 2, 2, 2, 2, 2),
            "M05.abort.old.epoch": (1, 2, 2, 0, 2, 2),
            "M05.abort.next.tick.unchanged": (2, 2, 2, 0, 2, 2),
            "M05.reload.new.epoch": (3, 3, 3, 0, 2, 2),
            "M05.old.key.rejected": (3, 3, 3, 0, 2, 2)}
        require(len(rows) == 11 and {r["label"] for r in rows} == set(expected)
                and all(r["status"] == "PASS" for r in rows), "missing M05 true assertion")
        values = {r["label"]: r["actual"] for r in rows}
        for label, item in values.items():
            w = item["world"]
            require(w["provider"] == 1 and w["providerId"] == FISH
                    and tuple(w[k] for k in ("now", "publication", "staticVersion", "pending", "scenes", "entities"))
                    == expected[label], f"M05 actual state {label}")
        require(values["M05.conflict.preserve.pending"]["write"] == "Conflict"
                and values["M05.conflict.staged.original"]["write"] == "Conflict"
                and values["M05.invalid.preserve.pending"]["write"] == "InvalidInput", "M05 reject not observed")
        committed, abort, reload, last = (values[k] for k in ("M05.prior.pending.committed", "M05.abort.old.epoch",
                                                            "M05.reload.new.epoch", "M05.old.key.rejected"))
        require(committed["old"] == abort["old"] == abort["afterAbort"] == reload["old"] == last["old"]
                and committed["second"] == abort["second"] == reload["second"] == last["second"]
                and reload["current"] == last["current"]
                and reload["current"]["SceneEpoch"] > reload["old"]["SceneEpoch"]
                and last["oldZone"] == "NotFound" and last["newZone"] == "Visible"
                and values["M05.abort.next.tick.unchanged"]["tick"] == "Unchanged", "M05 actual epoch/zone wrong")
        pins = manifest_pairs(checked_file(root / "EVIDENCE.sha256",
                                           "a418c047daed692f5014f9546759f7098191ee7f1540c8069affc91d8bb05f9e"))
        require(len(pins) == 21 and all("/" not in name and "\\" not in name for name in pins), "M05 original archive")
        for name, digest in pins.items():
            checked_file(root / name, digest)
        result = json.loads(checked_file(root / "result.json",
                                         "80b31fa0c3083e1604eeb41575e14abd409ce5b43fb15cefd86006960d049008"))
        require(result["base"] == BASE and result["baseTree"] == BASE_TREE and result["productChanges"] == 0
                and result["productLeaves"] == 156 and result["configuration"] == "Release"
                and result["testSymbols"] == [] and result["status"] == "PASS" and result["pass"] == 11
                and result["fail"] == 0 and result["buildExit"] == result["runExit"] == 0
                and result["providerId"] == FISH and set(result["allLabels"]) == set(expected)
                and {r["path"]: r["sha256"] for r in result["suiteLeaves"]} == fixture
                and result["sourceManifestSha256"] == CORE and result["stdoutSha256"] == sha(actual)
                and result["pdbContainsExactProgramSourceSha256"] is True, "M05 frozen actual result")
        checked_file(root / "core-after.sha256", CORE)
        dlls = json.loads(checked_file(root / "producer-consumer.json",
                                      "48e2304f46ec409c1a6b1165381f92ab434f8768dc534d9802ab6072d31ec001"))
        require(len(dlls) == len({r["dll"] for r in dlls}) == 22 and result["actualProducerDllCount"] == 21
                and all(r["sha256"] == r["runtimeSha256"] and r["probeAbsent"] is True for r in dlls)
                and any(r["sha256"] == result["consumerSha256"] for r in dlls)
                and {"WorldSpatial.A11.dll", "WorldSpatial.A24.dll", "WorldSpatial.Static.dll"} <= {r["dll"] for r in dlls},
                "M05 real producer/consumer mismatch")
        verified.append("ST-M05.actual-conflict-abort-reload")
    except (ValueError, KeyError, OSError, TypeError) as error:
        pending.append(f"ST-M05: {error}")


def check_l02_raw(root):
    positive = (root / "positive-v2.stdout").read_text().splitlines()
    require(positive[-1] == "L02_STRUCTURE count=85 failures=0"
            and (root / "positive-v2.exit").read_bytes().strip() == b"0"
            and (root / "build-positive-v2.exit").read_bytes().strip() == b"0", "L02 actual positive exit")
    labels = [line[5:] for line in positive if line.startswith("PASS ")]
    require(len(labels) == len(set(labels)) == 85 and not any(line.startswith("FAIL ") for line in positive),
            "L02 missing unique real assertions")
    rows = [load(line) for line in positive if line.startswith("{")]
    groups = {(r["N"], r["O"], r["Kind"]): r for r in rows}
    require(len(rows) == len(groups) == 20 and set(groups) == {
        (n, o, k) for n in (32, 320) for o in (2, 20) for k in ("empty", "pose", "focus", "remote", "member")},
        "L02 actual M/10M matrix absent")
    keys = ["New.Visit.Cell.StaticSpatialIndex.607", "New.Visit.Local.StaticSpatialIndex.611",
            "New.Visit.Local.StaticSpatialIndex.629", "New.Visit.Cell.StaticSpatialIndex.633",
            "New.Visit.Cell.StaticContributionReducer.55", "New.Visit.Local.StaticContributionReducer.100",
            "New.Journal.StaticContribution", "L02.Copy.StaticNotificationElements",
            "L02.Copy.StaticReadKeys", "New.Visit.Observer.PublicFacadeStatic.186",
            "New.Visit.Observer.StaticObserverTransaction.164"]
    for n, o, kind in groups:
        r = groups[n, o, kind]
        c = r["ActualCounts"]
        vector = tuple(c.get(key, 0) for key in keys)
        if kind == "focus":
            require(vector == (2, 2, 2, 3, 5, 3, 3, 2, 0, 1, 0) and r["Notices"] == 2,
                    "L02 focus actual buckets/Large/S/tuple/copy")
        elif kind == "member":
            require(vector == (0, 0, 0, 0, 1, 1, 1, 1, 0, 1, 2) and r["Notices"] == 1
                    and c.get("New.Visit.Observer.StaticSubscriptionBook.405") == 2, "L02 member local delta")
        else:
            require(not any(vector) and r["Notices"] == 0, f"L02 unnecessary static work {kind}")
            if kind != "remote":
                require(all(not val for key, val in c.items() if "Static" in key or key.startswith("L02.")),
                        f"L02 static work in {kind}")
        require(c.get("L02.Forbidden.WorldStaticScan", 0) == 0, "L02 real full world scan")
        require(r["Status"] == ("Unchanged" if kind == "empty" else "Published")
                and r["Version"] == r["VersionBefore"] + (kind != "empty")
                and r["Poses"] == (kind == "pose"), "L02 actual public state")
        require({k: v for k, v in c.items() if "Static" in k or k.startswith("L02.")}
                == {k: v for k, v in groups[32, 2, kind]["ActualCounts"].items() if "Static" in k or k.startswith("L02.")},
                "L02 fixed actual attention differs with scale")
    for mutant, label, key, count in (
        ("mutant-scan", "N-L02-full-static-scan 320", "L02.Forbidden.WorldStaticScan", 324),
        ("mutant-S", "N-L02-realS-not-candidate 320", "New.Visit.Cell.StaticContributionReducer.55", 3),
    ):
        lines = (root / (mutant + ".stdout")).read_text().splitlines()
        samples = [load(line) for line in lines if line.startswith("{")]
        require(lines[-1] == "L02_STRUCTURE count=13 failures=1"
                and [l for l in lines if l.startswith("FAIL ")] == ["FAIL " + label]
                and len(samples) == 1 and samples[0]["N"] == 320 and samples[0]["O"] == 20
                and samples[0]["ActualCounts"][key] == count
                and (root / (mutant + ".exit")).read_bytes().strip() == b"1"
                and (root / ("build-" + mutant + ".exit")).read_bytes().strip() == b"0",
                f"L02 precise real mutant {mutant}")


def check_l02(repo, root, audit, verified, pending):
    if root is None:
        pending.append("ST-L02: original static structural M/10M and mutant evidence directory absent")
        return
    try:
        pins = manifest_pairs(checked_file(root / "EVIDENCE.sha256",
                                           "9a4a7963eec4650717bdffef0e807c47b26502c3858bc67a97526f38d292854c"))
        require(len(pins) == 59 and all("/" not in name and "\\" not in name for name in pins), "L02 original archive")
        for name, digest in pins.items():
            checked_file(root / name, digest)
        check_l02_raw(root)
        result = json.loads(checked_file(root / "result.json",
                                        "5798b268e231f0338ae234b1d38348efd16b93e31dbc9cc7523875b1954462ee"))
        require(result["baseCommit"] == "9e2f289f084de89d3a0b691b0fa1cc60af7a5b02"
                and result["positive"]["checks"] == result["positive"]["unique"] == 85
                and result["positive"]["failures"] == result["positive"]["exit"] == 0
                and result["positive"]["fixedAttentionCountsSame"] is True
                and result["positive"]["symbols"] == ["C2_ATOMIC_TEST", "C2_STATIC_TEST"]
                and result["initialOracleRedPreserved"] is True and result["actualProductionDiagnosticLeaves"] == 157
                and result["ordinaryRelease"] == {"exit": 0, "actualDllsProbeAbsent": 21,
                                                  "twoCopyLeavesExactlyEqualWhenBothTestSymbolsAbsent": True}
                and result["noPerformanceMeasurement"] is True, "L02 actual source/release result")
        closure = manifest_pairs(checked_file(root / "L02-actual-157-closure.sha256",
                                              "cb8a89d9712ce2b4d34ec95c617b78fe20f9e5484d14e4cadba21abdc4f993c2"))
        changed = {r["path"]: r for r in result["changedGuardedCopies"]}
        require(len(closure) == 157 and len(changed) == 2
                and all(closure[p] == row["L02"] for p, row in changed.items()), "wrong diagnostic closure")
        # The approved final target includes both X07 and the two reviewed conditional
        # L02 copy probes. Bind the actual 157 diagnostic source leaves, not the
        # old 156 ordinary source identities.
        if TARGET != BASE:
            for path, digest in closure.items():
                require(source_sha(repo, TARGET, path) == digest
                        and sha((repo / path).read_bytes().replace(b"\r\n", b"\n")) == digest,
                        f"L02 final target source differs {path}")
            suite = {WORLD+"tests/Independent/StaticV2/L02/Program.cs":
                     "328b5dd2c1939ef824918758c0de0b624a7d21a615b6ce8fd226c8ba5def9637",
                     WORLD+"tests/Independent/StaticV2/L02/Independent.csproj":
                     "2c6bc569f3bf8291fe964030d553307500bb8c2a6603b05a1b94dde2edb837c8"}
            for path, digest in suite.items():
                require(source_sha(repo, TARGET, path) == digest
                        and sha((repo / path).read_bytes().replace(b"\r\n", b"\n")) == digest, "L02 final fixture")
        dlls = read_json(root / "ordinary-release-probe-absence.json")
        require(len(dlls) == len({r["dll"] for r in dlls}) == 21
                and all(r["probeAbsent"] is True for r in dlls)
                and (root / "ordinary-release.exit").read_bytes().strip() == b"0", "ordinary Release diagnostics active")
        require(audit is not None, "L02 independent review not bound")
        review = json.loads(checked_file(audit, "f498324142ecc3cb23622237ab385b7ab384f6695eb6266570b921011838879d"))
        require(review["status"] == "PASS" and review["card"] == "ST-L02"
                and review["baseCommit"] == result["baseCommit"] and review["candidateTree"] == "dc0dff4226984cda7ce7ab70bdfeb3accad098a5"
                and review["patchSha256"] == result["patchSha256"] and review["actualClosureSha256"] == result["actualClosureSha256"]
                and review["evidenceManifestSha256"] == "9a4a7963eec4650717bdffef0e807c47b26502c3858bc67a97526f38d292854c"
                and review["resultSha256"] == "5798b268e231f0338ae234b1d38348efd16b93e31dbc9cc7523875b1954462ee"
                and review["positiveUniquePass"] == 85 and review["matrixRows"] == 20
                and review["negativeFailures"] == ["N-L02-full-static-scan 320", "N-L02-realS-not-candidate 320"]
                and review["negativeExactObserved"] == [324, 3]
                and review["ordinaryGuardedSourcesEqual"] == 2 and review["ordinaryActualDLLsProbeAbsent"] == 21
                and review["productLogicChanged"] is False, "L02 independent review wrong scope")
        verified.append("ST-L02.actual-static-structure-independent")
    except (ValueError, KeyError, OSError, TypeError, subprocess.CalledProcessError) as error:
        pending.append(f"ST-L02: {error}")


def x08(args, verified, pending):
    path = args.repo / (WORLD + "tests/Independent/T04T06/X08/VerifyX08.py")
    if not path.is_file():
        pending.append("T04Gate: final X08 executable not installed in accepted gate checkout")
        return
    require(X08_GATE_SHA is not None and sha(path.read_bytes().replace(b"\r\n", b"\n")) == X08_GATE_SHA,
            "final reviewed X08 executable bytes not pinned")
    require(sha(args.x08_plan.read_bytes()) == T04_PLAN, "wrong approved T04 plan")
    command = [sys.executable, "-B", str(path), "--repo", str(args.repo), "--plan", str(args.x08_plan),
               "--evidence", str(args.evidence)]
    for flag in ("extra", "a24", "r0", "x07", "l02"):
        value = getattr(args, flag)
        if value is not None:
            command.extend(["--" + flag, str(value)])
    process = subprocess.run(command, capture_output=True, text=True)
    try:
        summary = load(process.stdout.splitlines()[-1])
        require(summary["kind"] == "summary" and summary["card"] == "X08"
                and summary["acceptedCommit"] == BASE and summary["targetCommit"] == TARGET
                and summary["targetTree"] == TARGET_TREE and summary["coreManifestSha256"] == CORE
                and summary["worldExecuted"] is False
                and summary["planSha256"] == T04_PLAN and summary["manifestV2Sha256"] == V2
                and summary["acceptedDeltaV3Sha256"] == V3, "foreign X08 result")
        require(process.returncode == 0 and summary["status"] == "PASS" and summary["pending"] == []
                and REQUIRED_X08 == set(summary["verified"]),
                "X08 not fully verified: " + repr(summary.get("pending")))
        eq = summary["ordinaryReleaseEquivalence"]
        require(eq["ordinaryReleaseEquivalentPaths"] == 31 and eq["l02OverlayEquivalentPaths"] == 2
                and eq["ordinaryReleaseProbeAbsentDlls"] == 21
                and eq["targetDiagnosticClosureSha256"] == "cb8a89d9712ce2b4d34ec95c617b78fe20f9e5484d14e4cadba21abdc4f993c2"
                and eq["reviewedManifestSha256"] == summary["x07ReviewedManifestSha256"]
                == "e7ef0660ae7c04fb9907edd387082d57d3b7a558794d8c4384fcefb69bb2d458"
                and eq["l02ReviewedManifestSha256"] == "9a4a7963eec4650717bdffef0e807c47b26502c3858bc67a97526f38d292854c",
                "X08 final target ordinary Release equivalence missing")
        verified.append("T04Gate.X08.actual")
    except (ValueError, KeyError, IndexError, TypeError) as error:
        pending.append(f"T04Gate.X08: {error}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    for flag in ("repo", "plan", "evidence", "x08-plan"):
        parser.add_argument("--" + flag, type=Path, required=True)
    for flag in ("extra", "late-fixture", "typed-independent", "m05", "l02", "l02-audit", "a24", "r0", "x07"):
        parser.add_argument("--" + flag, type=Path)
    args = parser.parse_args()
    args.repo = args.repo.resolve()
    args.evidence = args.evidence.resolve()
    verified, pending = [], []
    try:
        require(sha(args.plan.read_bytes()) == PLAN, "wrong approved static V3 plan")
        cases, core, delta = bind_target(args.repo, args.evidence)
        check_static(args.evidence, args.repo, cases, args.late_fixture, verified, pending)
        check_external(args.evidence, cases, args.extra or args.evidence.parent, verified, pending)
        check_typed(args.evidence, args.repo, cases, core, delta, verified, pending)
        # True independent typed receipt and M05 source coverage must be bound, not inferred.
        # These are resolved by the precise original receipt adapters, not user-supplied booleans.
        check_m05(args.repo, args.m05, verified, pending)
        check_l02(args.repo, args.l02, args.l02_audit, verified, pending)
        check_independent_precision(args.repo, args.evidence, args.typed_independent, core, delta, verified, pending)
        if TARGET == BASE:
            pending.append("canonical integral target not yet frozen")
        x08(args, verified, pending)
    except (ValueError, TypeError, KeyError, OSError, subprocess.CalledProcessError) as error:
        pending.append(str(error))
    print(json.dumps({"kind": "summary", "card": "ST-Z03", "status": "BLOCKED" if pending else "PASS",
                      "acceptedCommit": BASE, "targetCommit": TARGET, "targetTree": TARGET_TREE,
                      "planSha256": PLAN, "coreManifestSha256": CORE,
                      "manifestV2Sha256": V2, "acceptedDeltaV3Sha256": V3, "windowsDeltaV4Sha256": V4,
                      "verified": verified, "pending": pending}, ensure_ascii=False))
    return 2 if pending else 0


if __name__ == "__main__":
    sys.exit(main())
