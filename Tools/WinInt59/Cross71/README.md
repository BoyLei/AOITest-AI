# Cross71 observer companion

Standalone .NET 10 Release driver for https://github.com/BoyLei/AOITest-AI, product 4c443b6769c65c562cf34c212f95857d6273c1e6. The original Cross source and its historical no-observer timing remain independent. No production changes. Build outputs stay under the usual bin and obj directories. Run in a clean checkout on an idle host with no concurrent benchmark. Use an unused CSV path.

```sh
d=Tools/WinInt59/Cross71
dotnet build "$d/Cross71.csproj" -c Release -m:1 -p:Optimize=true -p:UseSharedCompilation=false -p:NuGetAudit=false --disable-build-servers
dotnet "$d/bin/Release/net10.0/Cross71.dll" 15 > cross71.csv
```

The argument is the positive number of fresh worlds. Keep rounds 0–2 as startup and report rounds 3–14 separately, including mean, nearest-rank P95 and actual max. Also report the all-round max. A failed assertion exits nonzero and invalidates the run. Verify all 15 rows, exact loaded production DLLs and SHA on each host. Compare versions on the same machine.

Each world starts at tick 0 with FishMMO, width 8, 17,625 dynamic boxes on a 125 × 47 grid of triples, 64 stationary controls and three static observers. Every dynamic entity has a guaranteed linear plan ending at 200. At tick 160 all receive off-path coordinates in one batch. Local X/Z centers move (4,4) to (8,4), (8,12) to (20,12), and (4,20) to (4,28). The last group changes only Z. There are 5,875 cases per group. No crowded cell or observer-removal coverage is claimed.

Validate exact Coarse keys, published buckets over the union of old and new keys, all observer/entity states, Visible and Preload lists, and one net batch per observer with 94, 47 and 125 changes. Compare complete handles, old/new zones and version without imposing callback order. Validation occurs outside timing. The callback copies borrowed notices into a preallocated buffer during Tick.

CSV input, tick and total use Stopwatch ticks. Convert by multiplying by 1000 / hz. Total includes SetPosition and Tick with callback capture. alloc is current-thread allocated bytes, pause100ns is the process pause delta in 100 ns units and g0–g2 are collection count deltas. The new target is total max ≤3 ms. Report startup separately and keep all outliers. This is a stress scenario with a fresh world per round, not a Unity runtime benchmark.

The commands above emit CSV only. Capture loaded DLL paths, load contexts, MVID and SHA-256 separately with the host binding audit outside the measured interval.
