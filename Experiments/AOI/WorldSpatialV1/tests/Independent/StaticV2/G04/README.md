# ST-G04 independent pure static grid consumer
Only `TryGetPointCell`, `TryGetClosedRange` and `TryGetCellRect`; no world, G05 footprint classification, T04, provider or performance. Actual StaticObservers project is referenced, which itself references the Contracts project. Expected results are hardcoded coordinate/edge arithmetic for widths 8/16, directly checked extreme representable indices and invalid cases; not computed via product WorldConventions.

After exact approved G04 patch has been verified/applied to detached e136f47 candidate, run from WorldSpatialV1:
```sh
python3 tests/Independent/StaticV2/G04/VerifyG04.py --root "$I" --evidence "$E"
```
Evidence path must be outside candidate and not exist. The runner builds isolated Release consumer, checks exact expected results/exit, then compiles separate actual StaticObservers source copies with one intentional mutation each: x truncation instead of floor (N-G04.ROUND_NEGATIVE), coarse layer replacing static on real point result (N-G04.STATIC_LAYER). Same unchanged normal consumer entry without fake output or fault flag must fail at exact label and exit1; correct product exits0. Candidate and test hashes remain unchanged.
