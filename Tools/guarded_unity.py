#!/usr/bin/env python3
"""Start exactly one AOITest Editor with fail-closed footprint watchdog and deadline."""
from pathlib import Path
import ctypes, os, re, subprocess, sys, time

root = Path(__file__).resolve().parent.parent
if root != Path.home() / "Code" / "AOITest":
    raise SystemExit(f"Unexpected project {root}")
exe = Path("/Applications/Unity/Hub/Editor/2022.3.62f3c1/Unity.app/Contents/MacOS/Unity")
out = root / "Artifacts"
out.mkdir(exist_ok=True)
# Keep any previous evidence separate.
for name in ("UnityMemorySmoke.txt", "UnityMemorySmoke.log", "GuardedPhase.txt", "UnityMemoryWatchdog.tsv"):
    path=out/name
    if path.exists():
        path.rename(path.with_name(path.name + "." + time.strftime("%Y%m%d-%H%M%S") + ".prior"))
prior = subprocess.check_output(["/bin/ps", "-axo", "pid,args"], text=True)
if re.search(r"^\s*\d+\s+.*?/MacOS/Unity(?:\s+\S+)*\s+-projectPath "+re.escape(str(root))+r"\b",prior,re.M):
    raise SystemExit("AOITest already running; refusing second launch")
cap = int(2.5 * 1024**3)
deadline = time.monotonic() + 90
start = time.monotonic()
proc = subprocess.Popen([str(exe), "-projectPath", str(root), "-executeMethod", "AOITest.AoiSceneSetup.Visual", "-aoi-smoke", "-aoi-guarded", "-logFile", str(out/"UnityMemorySmoke.log")], cwd=root)
def stop(reason):
    print(reason, flush=True)
    if proc.poll() is None:
        proc.terminate()
        try: proc.wait(timeout=4)
        except subprocess.TimeoutExpired: proc.kill(); proc.wait(timeout=4)
    return 9
# Darwin sys/resource.h rusage_info_v4 begins with a 16-byte UUID
# (two u64 slots), current footprint is slot 9, lifetime peak slot 30.
proc_rusage=ctypes.CDLL("/usr/lib/libproc.dylib",use_errno=True).proc_pid_rusage
proc_rusage.argtypes=[ctypes.c_int,ctypes.c_int,ctypes.c_void_p]
proc_rusage.restype=ctypes.c_int
def metric(pid):
    info=(ctypes.c_uint64*64)()
    if proc_rusage(pid,4,ctypes.byref(info)) != 0:return None,None
    current=int(info[9]);peak=int(info[30])
    if current<=0:return None,None
    return current,max(current,peak)
missing=0
with (out/"UnityMemoryWatchdog.tsv").open("w", buffering=1) as evidence:
    evidence.write("seconds\tpid\tphase\tfootprint_bytes\tpeak_footprint_bytes\tsource\n")
    try:
        while proc.poll() is None:
            if time.monotonic()>deadline:
                sys.exit(stop("Watchdog 90s time cap"))
            current,peak=metric(proc.pid)
            meta="kernel proc_pid_rusage v4"
            phase_path=out/"GuardedPhase.txt"
            phase=phase_path.read_text().strip() if phase_path.exists() else "Startup"
            evidence.write(f"{time.monotonic()-start:.2f}\t{proc.pid}\t{phase}\t{current or ''}\t{peak or ''}\t{meta}\n")
            if current is None:
                missing+=1
                if missing>=3 and proc.poll() is None:sys.exit(stop("No reliable footprint; fail closed"))
            else:
                missing=0
                if max(current,peak or 0)>cap:sys.exit(stop("Watchdog 2.5 GiB cap"))
            time.sleep(.45)
    finally:
        if proc.poll() is None: stop("Watchdog ending with Editor alive")
print(f"AOITest editor exited {proc.returncode}", flush=True)
sys.exit(proc.returncode or 0)
