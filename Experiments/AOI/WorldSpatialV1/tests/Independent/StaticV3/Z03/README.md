# ST-Z03 · preparation only

This read-only Python 3.11 entry inspects independently captured results. It cannot
issue a pass. The approved `StaticObserver-Contract-Plan-v3.md` is absent at
`3a4d2e761777d3191e403203956816cfb38873a2`. The V3 SHA-256 comes from the historical
C00 fixture. The catalog alone gives no final acceptance rules. No files under
`StaticV2` or `T04T06` participate in the new runner.

From this directory in the [AOITest checkout](https://github.com/BoyLei/AOITest-AI),
run `python -B test_z03.py -v` for the local guards. The separate inspection command
uses the original plan, a sealed capture and its independently recorded SHA-256.

```text
python -B VerifyZ03.py --card ST-Z03 --plan PLAN --evidence CAPTURE --evidence-sha256 SHA256
```

Use `python3` on hosts where that is the Python 3 launcher. The entry locates the
checkout from its own path, reads local files and calls Git for ancestry. It never
builds, runs suites, downloads, writes reports or changes settings. A missing
input, stale binding, bad result or unresolved dependency rejects with exit 2.
Only the guard command can succeed. Preserve the original capture on rejection.

## Bound inputs

The preparation format is a JSON object keyed by the exact invocations below.
Each value carries `head` (exact capture HEAD descended from the pinned base),
`productSha256`, `suiteSha256`,
`campaignSha256`, `actualProviderId`, `exitCode`, `stdout` and `stderr`. Use raw process
streams and exit status. The digest must come from the independent capture owner.
A locally rehashed summary or a requested provider cannot establish provenance.

| Invocation | Required evidence |
| --- | --- |
| `FinalStaticPublic` | 66 unique public query, callback, pool and isolation checks |
| `StaticExternalConsumer --post-z01` | 21 checks including the real interface and two-stream snapshot and replay |
| `T04Z01PoolAtomic` | 26 checks including actual late identity fault, pool use, restoration and same-tick retry |
| `T04X01Gaps` | 45 checks including native Fish ticket, moved entity and static membership fault, exact restoration and retry |
| `StaticCombinedCampaign` | 1,915 assertions, 17 frames, 31 static and 17 dynamic transitions, 12 shared observer/version pairs, raw and typed A17 events |
| `StaticCombinedCampaign --negative=fill-hole` | Exit 1, marker and first failure `frame.final.static.single` on frame 2 |
| `StaticCombinedCampaign --negative=drop-static` | Exit 1, marker and first failure `delta.A17.static` on frame 1 |

All runs must share the same source and test hashes. Hash each file's bytes with
SHA-256, sort by repository-relative POSIX path and hash the UTF-8 concatenation
of `<hex>  <path>\n`. Only the separate Git content pins normalize CRLF to LF.
The product covers 156 static host and linked source/build files plus 19 A21 and
Replay files. The four local test directories contribute nine leaves. The four
[Z02 source files](https://github.com/BoyLei/AOITest-AI/commit/d6bf7b5610ed70ff6c24f1eb3844db4da5e9f9b7)
are pinned separately and absent on this base. Their backup contains no raw runs.

The frozen Z02 code checks the host's actual Fish ID and kind. X01 checks the real
provider and native ticket. Several other entries do not emit the provider ID.
Never fill it from a CLI choice. The capture must independently establish it.
The rollback checks are supporting observations only. Final T14 coverage, true
typed A21 static precision and T04 X08/X07 still require reviewed final bindings.
The reflective Z01 cache probe and dynamic A21 precision cannot close that gap.
Reconcile with the original plan and re-freeze changed inputs before enabling
any success path.
