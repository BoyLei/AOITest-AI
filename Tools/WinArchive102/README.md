# Windows 4c experiment archive

Source baseline 4c443b6769c65c562cf34c212f95857d6273c1e6. Archive parent
1f40cbffd9dda3873efec9296475d8cce6966621 already contains WinX91, WinX96 and
WinX99. Cross71 and common Life59/Steady drivers remain at 9ee4b4f6.
No patch is applied to the product. No production acceptance or 3 ms pass.

## Inventory and limits

Each Candidates patch is a separate alternative against 4c. Never apply
the directory as a series. Inspect a single patch with git apply --check
in an isolated clean 4c checkout. Revert the archive commit to remove
this collection. SHA256SUMS covers archived source bytes.

| Source | Status |
| --- | --- |
| X61, X62, X63 | HOLD. Recovered individual A-to-B source deltas. Local checks do not resolve full-frame tail risk. |
| X64 | HOLD after repeat checks. Export of local 721f8a709e64c3f480e5188b75c5e6692921f7bb. |
| X72 | Isolated singleton experiment. Superseded for review, no integration approval. |
| X75 and X77 | Alternative Dot observer experiments as evaluated on Windows. Functional checks scoped to their fixtures. Unstable peaks, HOLD. |
| X80, X81, X83, X84, X86 | Original Windows static candidates sent for separate review. No general Windows acceptance claimed. HOLD. |
| X82 | Same bytes as X93 due scratch. Allocation reduction, unstable reverse peaks. Legacy non-thin rollback red in both arms. HOLD. |
| X92 | Independent A14 enumeration candidate as tested on Windows. Local allocation result only, tail risk. HOLD. |

Probes are separate diagnostic diffs against 4c, including local instrumentation
and runner compatibility changes. X72 stage A matches X71 Probe. Some
probes depend on their matching harnesses and local instrumentation.
Fixtures stores individual sources, with .txt appended to C# files to
exclude them from compilation. Files are historical inputs, not a complete
build or standalone runner distribution. No private logs, runtime binaries
or environment setup are included.

X98 retains the failed motion anchor counterexample. X99 results.py and
X100 verify.py expect their original private CSV layout. X100 Move.cs
contains a timing split only. X101 was a duplicate of K06 with no new code.
Original measurements and failures remain separate. This archival pass
did not rerun tests, validate Unity, or approve any candidate for release.
