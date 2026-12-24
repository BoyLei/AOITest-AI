# X08 evidence check

Run from the root of [AOITest-AI](https://github.com/BoyLei/AOITest-AI) with Git and .NET SDK 10.

```text
dotnet run --file Experiments/AOI/WorldSpatialV1/tests/Independent/T04T06/X08/VerifyX08.cs -- PLAN BINDING.json REVIEWED_BINDING_SHA256
```

Omit all three arguments to list requirements. The entry reads local files and prints JSONL. It never starts a workload. Exit 2 and `BLOCKED` are intentional until genuine X07 structural access and copy evidence has an independent verifier. No flag or receipt can clear that prerequisite.

Supply the original V3 plan bytes and an independently reviewed capture index with its out-of-band SHA-256. A digest computed from unreviewed inputs establishes no provenance. All file references have `path` and lowercase `sha256` fields. Relative paths resolve from the index directory.

- `productCommit` and `planSha` must match the reported pins. The checkout may differ from the product only under this entry.
- `producers` maps each of the 21 A24 dependency and host DLL filenames printed by the gate to its original build file. The gate reads managed metadata and the SDK commit stamp, then compares the actual copies beside each executable byte for byte by SHA-256.
- Each `runs` entry contains the tested `dll`, `args` array and raw `stdout`, `stderr`, `exit` files. Retain the original build and process receipts linking the executable, loaded binaries and output. Matching files on disk alone cannot prove execution.
- `A24.atomic` takes `["none","atomic"]`. The 15 Fish assertions and classifier witness must show rejection with stable version, clock, pose, ticket, callbacks and reads. Historical two-provider logs cannot qualify.
- `T04X01Gaps`, `T04PrecisionLate` and `T04Z01PoolAtomic` take `[]`. Their exact 45, 68 and 26 label inventories cover positive setup and retry plus real static, publication, observer, cache and pool faults. The X01 cases check native Fish tickets. Each executable checks its own injected faults and must exit zero with empty stderr.
- `T04.positive`, `T04.negative`, `DensePose` and `legacy` each also reference the original `workload` and independent `receipt`. These keys identify evidence groups in the index. Their original formats and independent verification are outstanding here. The gate records hashes only and keeps them pending. Negative evidence needs actual fault hits matched to the frozen expectations. Legacy evidence needs all six individual outcomes.

The original P00–P05 gate and its manifests stay frozen. Inventory checks can be inspected separately when a plan is missing or invalid. Only the final summary reports the X08 decision.
