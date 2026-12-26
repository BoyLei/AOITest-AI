# ST-Z03 final static integration evidence gate

This is a **test-only, read-only verifier** of the final static integration
evidence, not a product test runner or benchmark. It consumes the same immutable
V2/V3/V4 evidence used by X08. It does not rewrite, rerun, or recertify old
receipts against a different executable. Historical execution anchor: revision
`1d890663832b201f23b716361b95e4a0ea1bf3bb`, 156 ordinary core leaves.
The separately pinned final target includes the reviewed test-only X07 and L02
conditional probes, M05 tests and A22 guard. X08 proves the 31 X07 and two
L02 ordinary-Release-equivalent paths, not an equality of older and newer DLLs.

Run with Python 3.11+ and an accepted isolated checkout containing the actual
X08 gate:

```text
python -B VerifyZ03.py --repo REPO --plan ORIGINAL_STATIC_V3 \
  --evidence COMMON_EVIDENCE --x08-plan ORIGINAL_T04_V3 \
  --late-fixture ORIGINAL_LATE_AUTHOR_FIXTURE --typed-independent WINDOWS_TYPED_RAW \
  --extra ORIGINAL_EVIDENCE_PARENT --a24 WINDOWS_A24_RAW --r0 MAC_R0_RAW --x07 X07_RAW \
  --m05 M05_RAW --l02 L02_RAW --l02-audit L02_INDEPENDENT_REVIEW
```

Missing, stale, wrong-source or incomplete evidence returns exit 2; only the
actual independently bound complete result may return exit 0. The accompanying
`test_z03.py` exercises only rejection guards; never treats them as a product PASS.

- The common manifest pins and selected original artifact bytes are checked.
  The original 156 ordinary core leaves and eight accepted fixture delta leaves are
  matched to the historical target objects. Current target worktree additionally
  matches all 157 real diagnostic leaves and two exact L02 and M05 fixtures. The original static V3 plan and T04 V3 plan
  require exact bytes, not a reconstructed markdown copy.
- Z02's 1915 checks and exact two negative outcomes were captured on the
  original d6bf fixture. This fixture and its actual older build remain distinct
  from the accepted A21 additive precision entry; only immutable source and
  evidence bindings are shared. Per-frame model, raw and real A17 Recorder
  transitions are recomputed. Scene IDs in that fixture are fixed positive
  values, not a restriction on the general static identity contract.
- Typed precision author 177 and exact hole negative, followed by the distinct
  Windows independent 177/23 capture. The independent original raw/manifest,
  all 181 normalized source bytes, real 26 producer/24 actually loaded DLLs,
  148 PDB source checks and original EventPipe/host trace are bound to the same
  accepted source without equating Windows vs Linux executable hashes or HEAD.
- Z01 non-friend 9, real Host22, A17 21, public/pool66 and pool-atomic26; original
  G03 true reject-before-read/valid legacy forwarding and T14 real late-hook,
  physical ticket/cache/old-version restoration and same-target retry.
- The companion X08 must actually execute from the accepted gate checkout and
  supply its checked exit and matching summary including old A21/A23/A24/R0,
  dynamic/static T14 supporting cases, X07 and its independent review. No manual
  "PASS" flag, fake runner, or requested provider label can substitute.
- ST-M05 uses the actual new 11-check conflict/invalid-input/pending/Abort and
  reload case with frozen original source and 21 producer DLLs. ST-L02 separately
  consumes the 85-check actual M/10M static matrix, both true source mutants, 21
  ordinary Release binaries without probes, and independently signed evidence.
  Neither is inferred from older partial tests, X07's dynamic-only matrix, or past
  local zero-allocation experiments. Missing evidence remains explicitly BLOCKED.

No performance approval follows from this gate. Original source/receipt files
belong to the independent evidence archive rather than the public repository.
