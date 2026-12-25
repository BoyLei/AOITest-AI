# X96 and X97 — Windows appointment phase experiment

These are archived public-API test entry points for product revision
`4c443b6769c65c562cf34c212f95857d6273c1e6`. The tool branch builds on
`da80cddf24d23265b12983b8cb8b3023518d2ccf` and leaves WinX91 separate.
No production scheduling policy or default configuration is proposed here.

## What changes

Only setup changes. Both arms create 17,625 entities in handle order, one per
coarse cell, and a fixed observer. Both submit the same guaranteed linear
plan (0.125 m/s, absolute ValidUntil 4001) once per handle through SetMotion.
The horizon is 200 ms at 1,000 ticks/s. Both call Tick at 1, 21, …, 181.

* A submits all plans at 181. First due is 381.
* B submits ten contiguous groups at 1, 21, …, 181. First dues range from
  201 to 381. At 20 ms intervals only ten distinct phases fit this horizon.

Setup publication versions differ (2 vs 11). Tickets and revision histories
also differ. No further input occurs in the measured window. Published
positions stay fixed. This isolates deadline work and cannot establish
equivalence to a full-moving A22 workload or a production phase policy.

## Reproduce in a separate output directory

Use Windows x64, SDK 10.0.100 and Microsoft.NETCore.App 10.0.0. Compile each
source separately because they define the same ColdWindow type. Use the SDK
Roslyn csc.dll with /optimize+, net10.0 reference assemblies and all 22
matching Release WorldSpatial.*.dll files from the frozen product revision.
Keep those DLLs beside each executable with a matching net10.0 runtimeconfig.
The following PowerShell example assumes a fresh output folder containing
only those dependencies and sets the source directory to this folder.

```powershell
# Set $sdkRoot, $source and $out to absolute directories before use.
$dotnet = Join-Path $sdkRoot 'dotnet.exe'
$csc = Join-Path $sdkRoot 'sdk/10.0.100/Roslyn/bincore/csc.dll'
$ref = Join-Path $sdkRoot 'packs/Microsoft.NETCore.App.Ref/10.0.0/ref/net10.0'
$libs = @(Get-ChildItem -LiteralPath $out -Filter 'WorldSpatial.*.dll')
if ($libs.Count -ne 22) { throw 'Check frozen Release dependencies' }
$refs = @(Get-ChildItem -LiteralPath $ref -Filter '*.dll') + $libs
$argsRef = $refs | ForEach-Object { "-r:$($_.FullName)" }
$defs = '/define:RELEASE;NET6_0_OR_GREATER;NET7_0_OR_GREATER;NET8_0_OR_GREATER;NET9_0_OR_GREATER;NET10_0_OR_GREATER'
foreach ($name in 'Phase','Boundary','Diag') {
    & $dotnet $csc /nologo /optimize+ $defs "/out:$out/$name.dll" @argsRef "$source/$name.cs"
    if ($LASTEXITCODE) { throw "Compile failed for $name" }
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"},"configProperties":{"System.Reflection.Metadata.MetadataUpdater.IsSupported":false,"System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization":false}}}' |
        Set-Content -Encoding ascii -LiteralPath "$out/$name.runtimeconfig.json"
}
```

Run each command in its own process in the output directory using that
runtime. Save stdout CSV and stderr separately for every invocation. Stop
on any exception or nonzero exit. Preserve DLL hashes and runtime metadata.

```text
dotnet Phase.dll 16 A audit
dotnet Phase.dll 16 B audit
dotnet Boundary.dll 17625 A audit
dotnet Boundary.dll 17625 B audit
dotnet Phase.dll 17625 A timed
dotnet Phase.dll 17625 B timed
dotnet Phase.dll 17625 B timed
dotnet Phase.dll 17625 A timed
```

Phase warms a separate world then measures Tick only at 201, 221, …, 981.
Convert elapsed Stopwatch ticks using 1000 / Stopwatch.Frequency for ms.
Allocation is measured on the calling thread. Outside the clock, the fixture
checks published pose, shape, plan, layered keys, members, visibility, net
events and appointments. Both arms perform 70,500 dues and rechecks per
window, four per handle, none later than the corresponding A deadline.
Final window versions are 6 and 51. Boundary uses zero time fields and
extends to **4001, when all 17,625 expire together in both arms**.
Per-handle assertions run in memory. CSV contains frame aggregates and
digests, without a separate deadline trace for each handle.

## Archived observations and limits

Windows X96, two 40-frame windows per arm including idle frames.

| Arm | Mean ms | P95 ms | Max ms | Allocated B/frame |
| --- | ---: | ---: | ---: | ---: |
| A | 2.1950 | 19.1411 | 33.8078 | 190142.8 |
| B | 2.2564 | 2.4735 | 15.4676 | 185018.4 |

B reduced the observed maximum by 54.25% while mean time rose 2.8%.
Four B frames exceeded 3 ms. **The 3 ms peak criterion failed.**

X97 is a separate instrumented Windows diagnostic using
`dotnet Diag.dll 17625 B timed` and external EventPipe collection.
The diagnostic peak at tick 321 was 14.8956 ms with 13.0122 ms of
execution-thread JIT activity. X96 tick 921 lacked that trace, so its
15.4676 ms peak remains unattributed. Keep diagnostic times separate.

## Original SHA-256 digests

Source bytes retain their original line endings. Archives, private logs,
external collectors and compiled binaries are excluded from this directory.

```text
584ea84b6a6f004b13d0e58dd241c643941d2b117a6b882147a2034438f6e056  X96.zip
18afcd6b86322724650017600a99ed11c3d31d4239209bc1881f1deb39cf4e87  X96/Phase.cs
1c9a4a528a0c6168fa06098c2d2752e2fe9c39f81a2ecf2afcd9a31facb9ccb5  X96/Boundary.cs
8d20ecd46ca6721cbdb5e3d17473bdfb34b618c337f15980fe4139a0b3e26894  X97.zip
bcc7957c761e839f96cdfe5b6097c2ce28ce29853ae3f54a2ea786948ab14eea  X97/Diag.cs
```
