# X99 — moving from tick 1

Standalone Windows experiments against the frozen 4c443b6769c65c562cf34c212f95857d6273c1e6
Release libraries. Use the compiler and runtime setup in ../WinX96/README.md.
Compile each Move.cs separately as Move.dll. Use one process per command
and retain stdout CSV and stderr logs, including the loaded DLL hashes.

| Source | Arguments after dotnet Move.dll | Order |
| --- | --- | --- |
| Fixed/Move.cs | 16 A auditmirror | A then B |
| Fixed/Move.cs | 17625 A timed | A B B A |
| Mirror/Move.cs | 17625 A timedmirror | A B B A |

Replace A with the indicated arm for each launch. Only the 16-entity audit
continues to tick 4001. The first full-scale mirror warmup using Fixed failed
the cell assertion because index 133 wrapped into the next row. Mirror uses
column 133 on the original row. The original failure is retained in the X99
archive. Do not run the full-scale mirror with Fixed.

Both arms write every coordinate every 20 ms from tick 1 before submitting
plans for that tick. A submits all at 181. B submits ten consecutive groups
at 1 through 181. The common path advances at 0.125 m/s from tick 1, so each
plan starts from the current position. X98 started movement at tick 181 and
lost earlier plans. Its counterexample still applies. Setup work, public
appointment histories and plan submission times differ between arms.

The clock covers SetPosition and Tick from 201 through 981. Coordinates,
observer enqueue, queries and assertions are outside the clock. Same-tick
writes precede due processing. ProcessedDue was zero in both arms.

| Historical Windows observation | Mean ms A / B | Max ms A / B | Rechecks per window A / B |
| --- | --- | --- | --- |
| Fixed | 6.15283 / 5.71935 | 25.8005 / 6.5339 | 70500 / 70500 |
| Mirror | 6.05498 / 6.44004 | 22.4921 / 18.9221 | 70526 / 70527 |

Mirror moves the observer twice and displaces one entity at 421. The first
entity renewed once more in B before displacement. Mean time rose in B.
The audit observed simultaneous termination of the remaining 15 plans at
4001. No full-scale timing covered that deadline. Every measured frame was
over 3 ms. No separate clock distinguishes input from Tick. These observations
do not establish a production scheduling policy.

Source SHA-256 from X99.zip (9d653fe48f40e3e9ada4968537c2049965047596ba3504f6bd2d4407a02e538d)

- Fixed/Move.cs 946d8b6f03f5186d615d3857ebd375283efb8eea080cf8818f981906d5f9141b
- Mirror/Move.cs af5e8f90834f963eb0d8a1fc18230ec68f1d1ed072f2df2ad5e9419f73fc1ddb
