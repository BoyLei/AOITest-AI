# A00 · public-contract acceptance

**PASS, contract only.** This card adds an isolated C# contract, coordinate/time conventions, a finite script witness, and independent consumers. No spatial backend, entity store, real AOI world, real Fish adapter or frame-performance result is delivered by A00. The E03/E07 and full public-entry integration claims remain for A23/A24/A21.

## Frozen inputs

| Input | SHA-256 |
|---|---|
| Contract and five canonical leaves | `9e6a4ba673b2a0cc25fcf8dca3bffd86584b3c8d92653f28e062b40d9dd05749` |
| [Public source lock (16 leaves)](../../../Contracts/CANDIDATE.sha256) | `58d270b4ffe2927981e1452e5db315ef279d6cf7f3419cf8da69dafa81689eaf` |
| [Independent suite lock (four leaves)](suite.sha256) | `df33fa0e49b73642dba495457a6edf32a70e7c62dfd59ed28277b5888b0d1f2b` |

Only a documentation link changed before the public freeze. The five canonical contract leaves did not change. The suite lock was rebound and all checks were executed against the new public lock; results from the earlier freeze were not substituted.

The original independent run archive contains 31 files; SHA-256 `e8a3441e3523a0b5b4438a0ac2616e025147306f0e03628898362f804be91584`. Publication omits raw machine-specific paths; the counters, individual checks, exit codes and log fingerprints are available below.

## Evidence and limits

- Release .NET SDK 10.0.100, Linux x86_64. Author: [27 contract checks](../../../Contracts/evidence/author-selftest.txt); independent: [97 unique passing assertions](evidence/assertions.jsonl). Treat the scripted-world cases as contract witnesses, not production integration.
- [Execution receipt](evidence/receipt.public.json): 4 expected C# compile failures (distinct type, readonly writes, escaping borrow, unavailable API); 2 math mutants and 2 script mutants built and then failed at the intended assertions. 15 commands with exit codes and SHA-256 for their output streams. Local directories are redacted in this public receipt.
- Independent review passed this source-and-suite pair for A00 only. The available Mac SDK was 10.0.404, outside the frozen 10.0.1xx requirement. **No Mac test was run**. No Unity or performance test was run.
- Existing repository-wide style gate exits 1 for four pre-existing Assets files: AoiPerformanceStats, AoiCameraBucketRegression, AoiFrustumBenchmarkEditor and AoiMovingBenchmarkEditor. It does not cover this experiment. None of those files changed and repository-wide green is not claimed.

To reproduce, use Python 3.9+ and the pinned .NET SDK 10.0.1xx. Run from this directory and provide a fresh output directory. No credentials, external packages or Unity are required:

```sh
python3 run.py --source ../../.. --lock source.sha256 \
  --lock-sha 58d270b4ffe2927981e1452e5db315ef279d6cf7f3419cf8da69dafa81689eaf \
  --suite-sha df33fa0e49b73642dba495457a6edf32a70e7c62dfd59ed28277b5888b0d1f2b \
  --output /tmp/a00-public-replay-new
```

Rollback: revert this card's dedicated commit. If dependent cards have already landed, revert them in reverse dependency order first; do not reset or rewrite history.
