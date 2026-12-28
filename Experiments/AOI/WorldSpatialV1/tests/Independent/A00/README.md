# C00 | independent public-contract consumer

This tests the frozen A00 consumer signatures and actual WorldConventions math. The finite author ScriptWorld is challenged by this test's independent expected identities, states and version transitions. No fake or contract compile proves actual E03/E07 (A23 Reference + Fish) or full public integration (A24). Do not label this an AOI correctness or speed result. No package feed/Unity needed.

Standalone Python 3.9+ and .NET SDK 10.0.1xx, no third party dependencies. Start outside the user's checkout. Inputs: the WorldSpatialV1 containing Contracts/ and its Probe fixture, reviewed source.sha256 and expected SHA, four-file suite.sha256 and expected SHA. Output directory must not already exist. The runner copies ONLY verified input files to a disposable directory; all build writes and the deliberate red-control mutations occur in that disposable directory. Flags --dotnet optional absolute executable. Use exact published transport/manifest hashes from the handoff, not computed anew on the receiver.

```sh
python3 run.py --source /isolated/WorldSpatialV1 --lock source.sha256 --lock-sha SOURCE_SHA --suite-sha SUITE_SHA --output /new/absolute/C00-HYF2
```

Only PASS_CONTRACT_ONLY is green. Keep receipt.json plus all original stdout/stderr, with independent reviewer validation. The wrong-type, readonly-write, borrow-escape and missing-call red builds must fail for their specific compiler causes; two still-compilable math mutants and two finite-fixture mutants (always-miss ID and generation ignored) must fail their designated golden assertions. The source manifest rejects missing, duplicate, different or escaping inputs. Output distinguishes real contract-value tests from finite fixture and from unexecuted product. Bulk buffer failure guards include a zero-length span over caller-owned storage; with a one-entity fixture a nonzero insufficient span cannot be produced. A20/A24 cover nonzero short capacity and full product semantics. This suite uses finite explicitly in-scope positions; no tolerance is inferred at an exact tie.

If host SDK, source, fixture, output directory or oracle differ, stop; do not edit the checkout, change expected answers or retry an existing receipt. The runner makes no Git commits or pushes.
