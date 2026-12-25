# INT59 representative runs

These three original drivers use the public world API. The product tree is frozen at 4c443b6769c65c562cf34c212f95857d6273c1e6. Copy only Tools/WinInt59 to the matching baseline checkout for paired runs. Use separate clean Release directories, one process at a time. Capture stdout and stderr separately. Record SDK, assembly identities and Stopwatch.Frequency for each host. Convert raw elapsed ticks to ms with 1000 / Stopwatch.Frequency. Fields j and g use 100 ns units. Never compare raw times across hosts.

Run from the repository root with .NET SDK 10. The following example uses a POSIX shell.

```sh
set -eu
ws="$PWD/Experiments/AOI/WorldSpatialV1"
for n in Steady Cross Life59; do
  dotnet build Tools/WinInt59/$n/$n.csproj -c Release -m:1 -p:Optimize=true -p:UseSharedCompilation=false -p:NuGetAudit=false --disable-build-servers
done
dotnet Tools/WinInt59/Steady/bin/Release/net10.0/Steady.dll > steady.csv
dotnet Tools/WinInt59/Cross/bin/Release/net10.0/Cross.dll 15 > cross.csv
dotnet Tools/WinInt59/Life59/bin/Release/net10.0/Life59.dll > life.csv
runner="$ws/Benchmarks/Cloud/BenchmarkRunner"
dotnet build "$runner/BenchmarkRunner.csproj" -c Release -m:1 -p:Optimize=true -p:UseSharedCompilation=false -p:NuGetAudit=false --disable-build-servers
for scenario in p01-move100-obs0-dense-simultaneous p01-move100-obs3-dense-dispersed; do
  dotnet "$runner/bin/Release/net10.0/BenchmarkRunner.dll" --session --source-root "$ws" --arms F1 --rounds 3 --warmup 2 --seed 20261224 --scenario "$scenario" --out "$PWD/$scenario"
done
```

Steady mode 0 is straight position input, mode 1 alternates motion. Retain all 80 frames and summarize frames 21–80 separately per mode. Cross mode 2 requires actual=17625, report rounds 3–14 and keep cold rows 0–2. Life59 uses 128 random replacements per batch, 16 warm frames, 32 measure frames and final restoration. Compare business fields, digests and published versions before timing. Use total for these drivers. For A22 use durationTicks from each measured F1 trace. Within Normal use poseOnlyDelta == 17625 for safety, otherwise recheck. Keep Due and Peak separate. Report mean, nearest rank P95, actual maximum and allocations. The 5 ms gate uses maximum.
