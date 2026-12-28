"""Read-only X08 evidence composition. Never runs a product or a benchmark."""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys

ACCEPTED = "1d890663832b201f23b716361b95e4a0ea1bf3bb"
ACCEPTED_TREE = "bb4777895d86805359cb01557b69e1d0ece2fc0d"
DIAGNOSTIC_COMMIT = "9e2f289f084de89d3a0b691b0fa1cc60af7a5b02"
DIAGNOSTIC_TREE = "bc5220a01aa8d5b108edac4cd9a414015d79c1b3"
# Replaced only with the coordinator-confirmed immutable final integration.
TARGET = "2eaf3451180c50e2f0629250fdf136d9eb2eb6ad"
TARGET_TREE = "9aac0e36ee02de6f452ee3fbbc5ac65d9e48af23"
L02_COMMIT = "b9479027199f6fed1c4a20d5ae8fc61de458e9a9"
L02_TREE = "dc0dff4226984cda7ce7ab70bdfeb3accad098a5"
L02_REVIEWED_MANIFEST = "9a4a7963eec4650717bdffef0e807c47b26502c3858bc67a97526f38d292854c"
SOURCE_OVERRIDES = {}
PLAN = "efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726"
CORE = "70179b811d3db2172e206affc86503f74dc62de830722557c1f3f51b15b00455"
V2 = "402c3f07c1b124c0ba736292396784f253fcd4f81c0a044d8b6e6996feae3332"
V3 = "482bffbafc0667667287a9f5d600876a1812924ebdc1f7a41926bb3bc8db1a14"
WORLD = "Experiments/AOI/WorldSpatialV1/"
TESTS = WORLD + "tests/Independent/"
DECLARED = {
    "A21.Geometry.independent", "A21.Motion.independent",
    "A21.world.final3a", "A21.observer.final3a",
    "A23.author.normal", "A23.independent.normal",
    "T04.DensePose63.author", "X01.gaps45.final3a",
    "G06.precision68.final3a", "T14.Late16.independent",
    "T05.T11.Quiet8.independent", "Z01.pool.atomic26.independent",
}
REMOTE = {"A24.independent.final.windows", "A23.R0.final.mac", "X07.candidate"}
# These source aliases are exact frozen tests, not arbitrary paths or replacement DLLs.
FIXTURES = {
    "T04.DensePose63.author": "T04FinalDensePose",
    "Z01.pool.atomic26.independent": "T04Z01PoolAtomic",
    "X01.gaps45.final3a": "T04X01Gaps",
}
# Authoritative original review/receipt bytes not copied inside V2. Retain actual
# source/producer identities, independent of the other executions' binaries.
EXTRA = {
    "A21.Motion.independent": [
        ("biaozi-A21-Motion-ac1-evidence-20261224/head.txt",
         "0fb7de39c2ec6e477fb593b3c1213f38b686b7b36d59e85127f623d61d12525f"),
    ],
    "A23.author.normal": [
        ("biaozi-A23-author-ac1-evidence-20261224/head.txt",
         "0fb7de39c2ec6e477fb593b3c1213f38b686b7b36d59e85127f623d61d12525f"),
    ],
    "G06.precision68.final3a": [
        ("Agui-G06-final3a-evidence-20261224/actual-dlls.json",
         "aed5bdb88d9ffd2c14a3b465b2a1b3df4c26e47430b78c86bfec1b81ca516184"),
    ],
    "T04.DensePose63.author": [
        ("Afu-T04-FinalDensePose-20261224/evidence/producer-author-bound.tsv",
         "2cc6dbd93a89f8a044f4c4259559c8f8a4a7bb87225bc0f325edf118c6c5baf4"),
        ("Afu-T04-FinalDensePose-20261224/evidence/test-consumer.sha256",
         "f9dd82427b08cabed79d73f0228640dd088447a7d57da034ba76f8f4b9cfe622"),
    ],
}
LATE_EXTRA = [
    ("Afu-Z03-T14-Late16-Independent-20261224/evidence/Program.cs",
     "5f30113c3bd666ceb11739f905321f8743299a02700370fb6fb98f98d118face"),
    ("Afu-Z03-T14-Late16-Independent-20261224/evidence/Author.csproj",
     "71d7aeeced9440afc59104e00fd7b5dd3aa49c4c52ea25e235be5caccc777912"),
    ("Afu-Z03-T14-Late16-Independent-20261224/evidence/producer-author-copied.tsv",
     "a36b5cede167db543e58ee09f5daa96a6268ecb5e7a9c0ab0840dff3fe1c392d"),
    ("Afu-Z03-T14-Late16-Independent-20261224/evidence/final-tree.txt",
     "49b1b2f3fe57da5d1a3a482bc3914e945179f93abdd1af4d6910c3eb8de03cdb"),
]
A24_FILES = {
    "binding.json": "4c46a56f3a45e48c98c3e0b358179fd80353b47868f167c2bd0d0bc61f37a93f",
    "build.command.txt": "13e342e7bacf981c9e5ffd8f2750698f02994b8b020551f2004891c7c0c0bee8",
    "build.exit": "5feceb66ffc86f38d952786c6d696c79c2dbc239dd4e91b46729d73a27fb57e9",
    "build.stderr": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
    "build.stdout": "55296ee4a61e9ee6efc324a0452eb35b033f3541499881e13728e2ad4f9dc834",
    "dll-bindings.json": "59bbaf5446e5e90f4023bcc4b9978568a2bdd9b2d833a9a161ad69c0c1aba3b5",
    "final-product.sha256": "8a00998fa23750f559325441312fb9219a169377bd93e539230636acf6b0f4b0",
    "physical-source-bindings.json": "62adccb87a2ea125a470fe710ae1a7498fc18e799ab15f77da5b1db4d891a534",
    "receipt.json": "c6ce7090da225865e10f8edae4f025f8fac2faea77fa4d2788101a6944feae38",
    "run.command.txt": "f6e64eb6e8025dc4340198934ff7b95561ee98adc1052a1dc30af5b0ef3444f5",
    "run.exit": "5feceb66ffc86f38d952786c6d696c79c2dbc239dd4e91b46729d73a27fb57e9",
    "run.stderr": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
    "run.stdout": "9f0a81daa2ba52192ad71bf0469c15b16dddb7b737e9a032b5e39692834ae4bd",
}
# Non-author X07 independent review accepted the exact reviewed manifest and approved
# 60ea1039...cd05, tree 5132b179...ca07, original archive 998891ba...70b4.
# Its exact 63-entry historical evidence manifest was independently matched
# against all 64 ZIP members. Never consume the final mutant test bin.
X07_REVIEWED_MANIFEST = "e7ef0660ae7c04fb9907edd387082d57d3b7a558794d8c4384fcefb69bb2d458"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def unique_pairs(pairs):
    result = dict(pairs)
    require(len(result) == len(pairs), "duplicate JSON property")
    return result


def load(data):
    return json.loads(data, object_pairs_hook=unique_pairs)


def raw(root, name, expected, size=None):
    root = root.resolve()
    path = (root / name).resolve()
    require(path.is_relative_to(root), "outside evidence root: " + str(name))
    value = path.read_bytes()
    require(sha(value) == expected and (size is None or len(value) == size),
            "raw hash/length " + str(name))
    return value


def original(root, entry):
    return raw(root, entry["path"], entry["sha256"], entry["bytes"])


def manifest(data):
    rows = [line.strip().split(maxsplit=1) for line in data.decode("utf-8-sig").splitlines()
            if line.strip()]
    require(all(len(row) == 2 and re.fullmatch(r"[0-9a-f]{64}", row[0]) for row in rows),
            "invalid source/DLL digest")
    result = {name.replace("\\", "/"): digest for digest, name in rows}
    require(len(result) == len(rows), "duplicate manifest path")
    return result


def git(repo, *args):
    return subprocess.check_output(["git", "-C", str(repo), *args], stderr=subprocess.PIPE)


def git_sha(repo, ref, path):
    return sha(git(repo, "show", ref + ":" + path))


def repo_source(repo, path, expected):
    physical = (repo / path).read_bytes()
    current = SOURCE_OVERRIDES.get(path, expected)
    require(current in {sha(physical), sha(physical.replace(b"\r\n", b"\n"))}
            and git_sha(repo, ACCEPTED, path) == expected and git_sha(repo, "HEAD", path) == current,
            "accepted source differs " + path)


def checked_binding(repo, evidence, binding, delta, fixture=None):
    hashes = manifest(original(evidence, binding["manifest"]))
    entries = {entry["path"].replace("\\", "/"): entry["actualSha256"]
               for entry in binding["entries"]}
    # G06's original executed test-source table uses its isolated absolute
    # location; V2 records the same two paths relative to the repository.
    def normalize_g06(path):
        for relative in (TESTS+"T04PrecisionLate/Program.cs", TESTS+"T04PrecisionLate/Independent.csproj"):
            if path.endswith("/"+relative) and relative in entries:
                return relative
        return path
    hashes = {normalize_g06(path): digest for path, digest in hashes.items()}
    require(hashes == entries and len(hashes) == binding["actualCount"], "closure vs actual manifest")
    for path, digest in hashes.items():
        if fixture:
            path = TESTS + fixture + "/" + path.rsplit("/", 1)[-1]
        if path in delta:
            require(digest == delta[path]["prior"], "wrong old fixture support")
            repo_source(repo, path, delta[path]["accepted"])
        else:
            repo_source(repo, path, digest)


def verified_local(repo, evidence, extra, row, accepted_delta):
    name = row["id"]
    require(row["status"] == "EXECUTED_SOURCE_EXACT" and row["runExit"] == 0,
            "not a real current execution")
    changes = {item["path"]: item for item in accepted_delta.get("testSupportAdditiveDifferences", [])}
    checked_binding(repo, evidence, row["sourceBinding"], changes)
    require(accepted_delta["actualExecutedProductSourceCount"] == row["sourceBinding"]["actualCount"]
            and accepted_delta["matchesAcceptedCommit"] + len(changes) ==
            accepted_delta["actualExecutedProductSourceCount"], "accepted delta incomplete")
    files = {Path(item["path"]).name: original(evidence, item) for item in row["rawArtifacts"]}
    require(any(key.endswith(".exit") and value.strip() == b"0" for key, value in files.items())
            and all(value.strip() == b"0" for key, value in files.items() if key.endswith(".exit")),
            "actual positive exit missing/failing")
    outs = [value.decode("utf-8-sig") for key, value in files.items()
            if key.endswith((".stdout", "run.log", "run-v1.log", "run.jsonl"))]
    require(len(outs) == 1 and re.search(row["expectedOutputRegex"], outs[0]), "actual normal output")
    if row["testSourceBinding"] is not None:
        checked_binding(repo, evidence, row["testSourceBinding"], {}, FIXTURES.get(name))
    elif name == "X01.gaps45.final3a":
        for path, digest in manifest(files["test-sources-before.sha256"]).items():
            repo_source(repo, TESTS + FIXTURES[name] + "/" + Path(path).name, digest)
    elif name in {"T14.Late16.independent", "T05.T11.Quiet8.independent"}:
        for path, digest in LATE_EXTRA:
            raw(extra, path, digest)
    else:
        raise ValueError("actual fixture not bound")
    for path, digest in EXTRA.get(name, []):
        files[Path(path).name] = raw(extra, path, digest)
    # Check each actual receipt's own DLL inventory, never compare unrelated
    # processes to a universal historical build.
    if name in {"A21.Geometry.independent", "A23.independent.normal"}:
        dlls = load(files["actual-dll-binding.json"])
        count = 24 if name.startswith("A21") else 21
        require(len(dlls) == len({r["consumer"] for r in dlls}) == count
                and all(re.fullmatch(r"[0-9a-f]{64}", r["sha256"]) for r in dlls), "actual DLL inventory")
    elif name == "G06.precision68.final3a":
        dlls = load(files["actual-dlls.json"])
        require(len(dlls) == len({r["dll"] for r in dlls}) == 21
                and all(r["producer"] and re.fullmatch(r"[0-9a-f]{64}", r["sha256"]) for r in dlls),
                "actual precision DLLs")
    elif name == "Z01.pool.atomic26.independent":
        dlls = load(files["actual-consumer-dlls.json"])
        require(len(dlls) == len({r["dll"] for r in dlls}) == 22
                and all(r["sha256"] == r["consumerSha256"] for r in dlls), "actual pool DLLs")
    else:
        name_key, count = next(((key, 24 if name.startswith("A21") or "Late16" in name or "Quiet8" in name
                                 else 21 if name == "A23.author.normal" else 22)
                                for key in files if key.endswith(("runtime-dll.sha256",
                                    "producer-bound-consumer.sha256", "consumer-dll.sha256"))), (None, 0))
        require(name_key is not None and len(manifest(files[name_key])) == count, "actual shared/local DLL inventory")
    if name == "T04.DensePose63.author":
        require("WITNESS reached=1 identity=True rows=True installedPose=True realSpatial=True physicalDue=True" in outs[0],
                "real late DensePose witness")
    fixed = {"X01.gaps45.final3a": (45, "1365a79f7751f76b03f21a561c577a3ab5852ba61bc6e97b34312e8da6520d34"),
             "G06.precision68.final3a": (68, "52e9702d95ca463f30b00f867cd57e5e4a93492a3e2fb12a085a18993036b66e"),
             "Z01.pool.atomic26.independent": (26, "dce5ebb527fb423728f1d4f31d093468bd3dd62889166e06c25d2377101b43b5")}
    if name in fixed:
        labels = [line[5:] for line in outs[0].splitlines() if line.startswith("PASS ")]
        count, digest = fixed[name]
        require(len(labels) == len(set(labels)) == count
                and sha("\n".join(sorted(labels)).encode()) == digest, "exact frozen fault/positive labels")


def verify_a24(repo, folder, core):
    data = {name: raw(folder, name, digest) for name, digest in A24_FILES.items()}
    receipt, binding = load(data["receipt.json"]), load(data["binding.json"])
    require(receipt["head"] == binding["head"] == "3a4d2e761777d3191e403203956816cfb38873a2"
            and receipt["suiteTree"] == binding["suiteTree"] == git(repo, "rev-parse",
                ACCEPTED + ":" + TESTS + "A24").decode().strip(), "actual A24 source tree")
    require(manifest(data["final-product.sha256"]) == core and binding["productManifestSha"] == CORE,
            "A24 executed product closure")
    physical = load(data["physical-source-bindings.json"])
    require(len(physical) == 156 and {r["path"]: r["git_blob_sha256"] for r in physical} == core
            and all(r["only_crlf"] and r["physical_sha256"] in {
                sha(git(repo, "show", ACCEPTED + ":" + r["path"])),
                sha(git(repo, "show", ACCEPTED + ":" + r["path"]).replace(b"\r\n", b"\n").replace(b"\n", b"\r\n"))}
                for r in physical), "A24 native physical/source receipt")
    dlls = load(data["dll-bindings.json"])
    require(len(dlls) == len({r["name"] for r in dlls}) == receipt["producerDLLs"] == 21
            and all(r["actualProducer"] and re.fullmatch(r"[0-9a-f]{64}", r["sha256"]) for r in dlls)
            and receipt["actualConsumerDLL"] == "7e4328cfeb16dd17195d7b58cae0a08b5123b4a3cb86b727d267953228cf5b69",
            "A24 actual independent native DLL binding")
    require(receipt["checks"] == receipt["passed"] == 645 and receipt["runExit"] == receipt["buildExit"] == 0
            and receipt["old631Missing"] == {} and receipt["allAtomicChecks"] == 15
            and not receipt["failedAtomic"] and not receipt["red"]
            and binding["old631Sha"] == "b271afd8bcec7d7129e50597325fe6e3aeccc3ec89081949c658deb72dfe790c",
            "A24 original631 comparison receipt")
    require(data["run.exit"].strip() == data["build.exit"].strip() == b"0" and
            not data["run.stderr"] and not data["build.stderr"], "A24 actual build/run failed")
    rows = [load(line) for line in data["run.stdout"].splitlines() if line]
    asserts = [r for r in rows if r["kind"] == "assert"]
    witnesses = [r for r in rows if r["kind"] == "atomicWitness"]
    require(len(rows) == 647 and len(asserts) == len({r["id"] for r in asserts}) == 645
            and all(r["ok"] is True for r in asserts) and len(witnesses) == 1
            and rows[-1] == receipt["summary"], "A24 complete original 645, not trimmed fake summary")
    old = raw(folder.parent, "A24-original-631.stdout.jsonl", binding["old631Sha"])
    old_rows = [load(line) for line in old.splitlines() if line]
    old_asserts = [r for r in old_rows if r["kind"] == "assert"]
    require(len(old_rows) == 633 and len(old_asserts) == 631 and all(r["ok"] is True for r in old_asserts)
            and old_rows[-1]["checks"] == 631 and old_rows[-1]["providers"] == 1
            and old_rows[-1]["failures"] == 0 and old_rows[-1]["result"] == "PASS"
            and not (Counter(r["id"] for r in old_asserts) - Counter(r["id"] for r in asserts)),
            "original raw 631 source labels absent or changed")
    labels = [r["id"] for r in asserts if ".a24.atomic." in r["id"]]
    require(len(labels) == 15 and sha("\n".join(sorted(labels)).encode()) ==
            "56e303786c2451e6ee3bcbd7a2fbf344457abd2e84203657dddd21539fdb2854", "A24 atomic labels")
    w = witnesses[0]
    require(w["provider"] == "FishMMO" and w["classifierFaultCalls"] == 1 and
            (w["threw"] is True or w["returnedStatus"] == "Unchanged") and
            (w["beforeVersion"], w["beforeClock"], w["beforeX"], w["beforeDue"], w["beforeRevision"], w["beforeZone"])
            == (2, 80, 7.5, 280, 2, "Visible") and w["previousCallbacks"] == w["afterCallbacks"] == 0
            and w["reservedObserverState"] == "NotFound"
            and all(w["before"+k] == w["after"+k] for k in ("Version","Clock","X","Due","Revision","Zone")),
            "A24 true early rejection witness")


def verify_r0(repo, folder, row, core):
    data = {r["path"]: raw(folder, r["path"], r["sha256"]) for r in row["remoteRawArtifacts"]}
    r = load(data["receipt.json"])
    source, run, build = r["actualSource"], r["run"], r["build"]
    require(source["head"] == "ac1b9a61c31f3e5fe2b1af1f971552f56d808918"
            and source["productFiles"] == 156 and source["productDiffs"] == []
            and manifest(data["product.sha256"]) == core
            and run["assertions"] == run["passed"] == 381 and run["failed"] == 0
            and build["projectOutputs"] == 24 and run["loadedProjectDllsIncludingRunner"] == 23
            and data["run.exit.txt"].strip() == data["build.exit.txt"].strip() == b"0",
            "R0 native receipt/closure")
    tests = manifest(data["test.sha256"])
    require(len(tests) == source["runnerFiles"] == 9, "R0 actual test files")
    for path, digest in tests.items():
        repo_source(repo, path, digest)
    producers = load(data["producer-dlls.json"])
    loaded = load(data["loaded-dlls.json"])
    cases = load(data["case-checks.json"])
    copies = {row["runnerCopy"]: row["sha256"] for row in producers}
    require(len(producers) == len(copies) == 24
            and all(row["sha256"] == row["intermediateSHA256"] == row["copySHA256"] for row in producers)
            and len(loaded["projectModules"]) == 23
            and all(copies[row["loadedPath"]] == row["sha256"] for row in loaded["projectModules"])
            and len(loaded["producedButNotLoaded"]) == 1
            and loaded["producedButNotLoaded"][0].endswith("WorldSpatial.A19.dll")
            and cases["sourceMatchedDistinctLabels"] == cases["assertions"] == 381 and cases["failed"] == 0
            and cases["allAssertionsFishMMO"] is True and cases["expectedCounts"] == cases["traceCounts"],
            "R0 actual producer/loader/case receipts")
    lines = data["run.stdout"].decode("utf-8-sig").splitlines()
    checks = [line for line in lines if line.startswith("ASSERT ")]
    require(len(checks) == 381 and all(re.match(r"ASSERT "+str(i)+r" PASS ", line)
            for i, line in enumerate(checks, 1)) and lines[-1].startswith("R0 PASS ")
            and lines[-1].endswith("providers=1 assertions=381"), "R0 complete raw normal")


def verify_x07(folder):
    require(X07_REVIEWED_MANIFEST is not None, "X07 independent exact final evidence manifest not yet signed")
    # The manifest pin is set exclusively after non-author verification. No
    # user-supplied hash, summary or claim may independently clear this prerequisite.
    files = {name: raw(folder, name, digest)
             for name, digest in manifest(raw(folder, "EVIDENCE.sha256", X07_REVIEWED_MANIFEST)).items()}
    result = load(files["result.json"])
    require(result["productBase"] == "3a4d2e761777d3191e403203956816cfb38873a2"
            and result["originalBaseline"] == "4d8c66caf6a8b7e5484232595901ebe82012966f"
            and result["diagnosticTree"] == "5132b17989fb3f19472d0117303ef19af4fdca07"
            and result["candidatePatchSha256"] == sha(files["X07-test-diagnostics.patch"])
            == "60ea1039cf9b2641f39f9c50525d036425d5832af601de8fb3a11f5b69afcd05"
            and result["actualDiagnosticClosureSha256"] == sha(files["X07-actual-157-closure.sha256"])
            == "f52476ab3c1af906259bc2966b47e44ca405442f971d432a292830f6b88e4c78"
            and result["actualLeaves"] == 157 and result["ordinaryProductBehaviorChanged"] is False
            and result["timingOrGCMeasured"] is False, "X07 diagnostic source/base binding")
    expected = {(n, o, kind) for n in (32, 320) for o in (1, 10)
                for kind in ("empty", "pose", "cross", "fixed8", "dense")}
    for mode, count in (("baseline", 36), ("candidate", 118)):
        name = mode + "-run-v2"
        lines = files[name+".stdout"].decode().splitlines()
        rows = [load(line) for line in lines if line.startswith("{")]
        keys = {(r["N"], r["O"], r["Kind"]) for r in rows}
        want = expected if mode == "baseline" else expected | {(32, 1, "failure"), (320, 1, "failure")}
        require(keys == want and len(rows) == len(want) and
                lines[-1] == f"X07_STRUCTURE count={count} failures=0" and
                not any(line.startswith("FAIL ") for line in lines)
                and files[name+".exit"].strip() == b"0" and not files[name+".stderr"],
                "X07 actual M/10M matrix " + mode)
        if mode == "candidate":
            require(all(not value for r in rows if r["Kind"] != "failure"
                        for key, value in r["Counts"].items()
                        if key.startswith(("New.GlobalScan.", "New.GlobalCopy."))),
                    "X07 candidate added whole-world scan/copy")
    for mutant, fault, key in (("scan", "N-X07-scan", "New.GlobalScan.MutantAllSlots"),
                               ("copy", "N-X07-copy", "New.GlobalCopy.MutantAllEntitySnapshots")):
        prefix = "mutant-" + mutant
        lines = files[prefix+".stdout"].decode().splitlines()
        rows = [load(line) for line in lines if line.startswith("{")]
        require(len(rows) == 1 and rows[0]["N"] == 320 and rows[0]["Counts"][key] == 320
                and [line for line in lines if line.startswith("FAIL ")] == [f"FAIL {fault} 320"]
                and files[prefix+".exit"].strip() == b"1" and not files[prefix+".stderr"]
                and files[prefix+"-build.exit"].strip() == b"0"
                and files["Mutant-X07-"+mutant+".patch"], "X07 real precise negative " + mutant)
    release = load(files["normal-release-probe-absence.json"])
    equality = load(files["normal-release-source-equality.json"])
    require(len(release) == len({r["dll"] for r in release}) == 21
            and all(r["probeAbsent"] is True and re.fullmatch(r"[0-9a-f]{64}", r["sha256"]) for r in release)
            and len(equality) == 31 and all(r["normalReleaseSourceExactlyEqual"] is True for r in equality)
            and files["normal-release-build.exit"].strip() == b"0", "X07 ordinary Release/no probe")
    return files, {r["path"] for r in equality}


def l02_overlay(repo, folder, x07_actual, equal_paths):
    require(folder is not None and L02_REVIEWED_MANIFEST is not None and L02_COMMIT is not None,
            "exact independently reviewed L02 ordinary-source overlay missing")
    data = {name: raw(folder, name, digest)
            for name,digest in manifest(raw(folder,"EVIDENCE.sha256",L02_REVIEWED_MANIFEST)).items()}
    result = load(data["result.json"])
    require(result["baseCommit"] == DIAGNOSTIC_COMMIT and result["baseTree"] == DIAGNOSTIC_TREE
            and result["patchSha256"] == sha(data["L02-full.patch"])
            == "c9d0276500838c0712fb9b8173e771460aecc0eb3682e6cd80d4e78b8227cade"
            and git(repo,"rev-parse",L02_COMMIT+"^{tree}").decode().strip() == L02_TREE,
            "L02 reviewed exact diagnostic parent, patch and tree")
    old = {r["path"]:r["X07"] for r in result["changedGuardedCopies"]}
    newer = {r["path"]:r["L02"] for r in result["changedGuardedCopies"]}
    allowed = {WORLD+"Integration/PublicFacade/PublicFacadeStatic.cs",
               WORLD+"StaticObservers/StaticObserverReadStore.cs"}
    require(set(old) == set(newer) == allowed and allowed <= equal_paths
            and all(x07_actual[p] == old[p] for p in allowed), "L02 exact two X07-source overlays")
    actual = manifest(data["L02-actual-157-closure.sha256"])
    require(len(actual) == 157 and actual == {**x07_actual, **newer}
            and result["actualClosureSha256"] == sha(data["L02-actual-157-closure.sha256"])
            == "cb8a89d9712ce2b4d34ec95c617b78fe20f9e5484d14e4cadba21abdc4f993c2",
            "L02 final exact 157-source overlay")
    tests = {TESTS+"StaticV2/L02/Program.cs", TESTS+"StaticV2/L02/Independent.csproj"}
    changed = set(git(repo,"diff-tree","--no-commit-id","--name-only","-r",L02_COMMIT).decode().splitlines())
    require(changed == allowed | tests and all(git_sha(repo,L02_COMMIT,p)==git_sha(repo,TARGET,p)
            for p in changed), "reviewed L02 four-leaf scope")
    release = load(data["ordinary-release-probe-absence.json"])
    require(result["ordinaryRelease"]["twoCopyLeavesExactlyEqualWhenBothTestSymbolsAbsent"] is True
            and result["ordinaryRelease"]["actualDllsProbeAbsent"] == 21
            and result["ordinaryRelease"]["exit"] == 0
            and data["ordinary-release.exit"].strip()==b"0" and len(release)==21
            and all(r["probeAbsent"] is True for r in release), "L02 ordinary Release equivalent")
    # Cross-check independently reviewed proof, without making L02 an extra
    # mandatory X08 business case. Z03 separately consumes its structural verdict.
    require(result["positive"]["checks"]==result["positive"]["unique"]==85
            and result["positive"]["failures"]==result["positive"]["exit"]==0
            and data["positive-v2.exit"].strip()==b"0"
            and data["positive-v2.stdout"].decode().splitlines()[-1]=="L02_STRUCTURE count=85 failures=0"
            and data["mutant-S.exit"].strip()==data["mutant-scan.exit"].strip()==b"1"
            and [x for x in data["mutant-S.stdout"].decode().splitlines() if x.startswith("FAIL ")]
                == ["FAIL N-L02-realS-not-candidate 320"]
            and [x for x in data["mutant-scan.stdout"].decode().splitlines() if x.startswith("FAIL ")]
                == ["FAIL N-L02-full-static-scan 320"], "L02 independently reviewed actual structural evidence")
    return actual, newer, sha(data["L02-actual-157-closure.sha256"])


def target_binding(repo, x07, l02, core):
    require(TARGET is not None and TARGET_TREE is not None, "coordinator final target not pinned")
    require(git(repo, "rev-parse", TARGET + "^{tree}").decode().strip() == TARGET_TREE
            and git(repo, "rev-parse", DIAGNOSTIC_COMMIT + "^{tree}").decode().strip() == DIAGNOSTIC_TREE,
            "target / independently backed-up diagnostic Git tree")
    git(repo, "merge-base", "--is-ancestor", TARGET, "HEAD")
    gate_files = {TESTS+"T04T06/X08/"+name for name in ("VerifyX08.py","CASES.md")} | {
                  TESTS+"StaticV3/Z03/"+name for name in ("README.md","VerifyZ03.py","test_z03.py")}
    changed = set(git(repo, "diff", "--name-only", TARGET, "--").decode().splitlines())
    untracked = set(git(repo, "ls-files", "--others", "--exclude-standard").decode().splitlines())
    require(changed | untracked <= gate_files, "unreviewed difference outside the exact gate tools")
    require(x07 is not None, "X07.candidate: missing exact original evidence directory")
    files, equal_paths = verify_x07(x07)
    diagnostic = manifest(files["diagnostic-changed-leaves.sha256"])
    actual_delta = set(git(repo, "diff-tree", "--no-commit-id", "--name-only", "-r",
                           DIAGNOSTIC_COMMIT).decode().splitlines())
    require(len(diagnostic) == 33 and actual_delta == set(diagnostic) and len(equal_paths) == 31
            and set(diagnostic) - equal_paths ==
            {TESTS+"T04X07Structure/Program.cs", TESTS+"T04X07Structure/Independent.csproj"},
            "independently reviewed 31 conditional product paths and two test paths")
    x07_actual = manifest(files["X07-actual-157-closure.sha256"])
    require(set(x07_actual) == set(core) | {WORLD+"Contracts/Public/X07StructureDiagnostics.cs"}
            and len(x07_actual) == 157 and {p for p,h in x07_actual.items() if core.get(p) != h} == equal_paths,
            "target normal core versus reviewed conditional diagnostic delta")
    actual, overlay, closure_sha = l02_overlay(repo, l02, x07_actual, equal_paths)
    for path, digest in diagnostic.items():
        require(git_sha(repo, DIAGNOSTIC_COMMIT, path) == digest
                and git_sha(repo, TARGET, path) == overlay.get(path,digest), "target diagnostic source differs " + path)
    for path, digest in actual.items():
        physical = (repo/path).read_bytes()
        require(git_sha(repo, TARGET, path) == git_sha(repo, "HEAD", path) == digest
                and digest in {sha(physical),sha(physical.replace(b"\r\n",b"\n"))},
                "target 157 exact actual diagnostic closure " + path)
    SOURCE_OVERRIDES.update({path: actual[path] for path in equal_paths})
    return {"diagnosticCommit": DIAGNOSTIC_COMMIT, "diagnosticTree": DIAGNOSTIC_TREE,
            "ordinaryReleaseEquivalentPaths": 31, "l02OverlayEquivalentPaths": len(overlay),
            "ordinaryReleaseProbeAbsentDlls": 21, "targetDiagnosticClosureSha256": closure_sha,
            "reviewedManifestSha256": X07_REVIEWED_MANIFEST,
            "l02ReviewedManifestSha256": L02_REVIEWED_MANIFEST, "l02Commit": L02_COMMIT,
            "l02OverlaySourceSha256": overlay}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--plan", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--extra", type=Path)
    parser.add_argument("--a24", type=Path)
    parser.add_argument("--r0", type=Path)
    parser.add_argument("--x07", type=Path)
    parser.add_argument("--l02", type=Path)
    args = parser.parse_args()
    verified, pending = [], []
    equivalence = None
    try:
        require(sha(args.plan.read_bytes()) == PLAN, "original reviewed V3 plan")
        require(git(args.repo, "rev-parse", ACCEPTED + "^{tree}").decode().strip() == ACCEPTED_TREE,
                "accepted product Git tree")
        git(args.repo, "merge-base", "--is-ancestor", ACCEPTED, "HEAD")
        core = manifest(raw(args.evidence, "final-product-156.sha256", CORE))
        require(len(core) == 156, "approved product core")
        equivalence = target_binding(args.repo, args.x07, args.l02, core)
        for path, digest in core.items():
            repo_source(args.repo, path, digest)
        v2 = load(raw(args.evidence, "manifest-v2.json", V2))
        v3 = load(raw(args.evidence, "accepted-commit-delta-v3.json", V3))
        require(v3["previousManifestV2SHA256"] == V2 and v3["newAcceptedCommit"] == ACCEPTED
                and v3["newAcceptedTree"] == ACCEPTED_TREE and
                {r["path"]: r["actualGitSha256"] for r in v3["coreLeafBindings"]} == core,
                "actual accepted V3 delta")
        rows = {r["id"]: r for r in v2["cases"]}
        deltas = {r["id"]: r for r in v3["executedCaseRebind"]}
        require(len(rows) == 35 and DECLARED <= deltas.keys(), "actual shared V2/V3 inventory")
        for name in sorted(DECLARED):
            try:
                verified_local(args.repo, args.evidence, args.extra or args.evidence.parent,
                               rows[name], deltas[name])
                verified.append(name)
            except Exception as exc:
                pending.append(name + ": " + str(exc))
        for name, path, handler in [
            ("A24.independent.final.windows", args.a24, lambda: verify_a24(args.repo, args.a24, core)),
            ("A23.R0.final.mac", args.r0, lambda: verify_r0(args.repo, args.r0, rows["A23.R0.final.mac"], core)),
            ("X07.candidate", args.x07, lambda: require(equivalence is not None, "X07 final target equivalent receipt")) ,
        ]:
            try:
                require(path is not None, "missing exact original evidence directory")
                handler()
                verified.append(name)
            except Exception as exc:
                pending.append(name + ": " + str(exc))
    except Exception as exc:
        pending.append("shared binding: " + str(exc))
    ok = not pending and set(verified) == DECLARED | REMOTE
    print(json.dumps({"kind": "summary", "card": "X08", "status": "PASS" if ok else "BLOCKED",
          "acceptedCommit": ACCEPTED, "targetCommit": TARGET, "targetTree": TARGET_TREE,
          "ordinaryReleaseEquivalence": equivalence, "coreManifestSha256": CORE, "planSha256": PLAN,
          "manifestV2Sha256": V2, "acceptedDeltaV3Sha256": V3, "x07ReviewedManifestSha256": X07_REVIEWED_MANIFEST, "verified": verified,
          "pending": pending, "worldExecuted": False}, ensure_ascii=False))
    return 0 if ok else 2


if __name__ == "__main__":
    sys.exit(main())
