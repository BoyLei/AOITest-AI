# A01 · Tests
From this folder using .NET 10.0.100 on Linux:
```sh
dotnet build -c Release DevSelfTest/DevSelfTest.csproj
dotnet DevSelfTest/bin/Release/net10.0/DevSelfTest.dll
```
Developer run: 0 warnings and 0 errors, 21,129 assertions, seed 17689. Includes 500 batches of 12 mixed operations, checked against separate committed/pending dictionary snapshots, plus focused retirement, cross-session alias, pending creation and abort, and row relocation cases. Developer output is recorded in `evidence/author.stdout`. Unit evidence only: no Unity, full world, or performance run.

Independent run (not the developer test): 133 normal checks and nine deliberate negative controls passed at the expected assertions in Linux Release. All ten raw outputs are recorded by the independent suite at its own evidence location. `evidence/acceptance.json` binds its SHA and the product. Distinct manifest digests for the same two sources arise from scope-relative versus WorldSpatialV1-prefixed filenames.
