# Growth D02 independent cases (frozen before candidate application)

Non-author test source only. C00 static gate remains untouched, this independent D02
directory owns its own source freeze. Actual core projects A12, A23, A24 must each
build independently. A23 probe references A23 real assembly (A11/A12 dependencies)
and exercises real Fish Schedule, Cancel, Reschedule, AdvanceTo, DrainDue; A12 book
and standalone A23 host with replacement and ordinary cancellation. A24 probe
references A24 real assembly; its linked A23 host must be present there.
The positive assertions include exact prior/new tickets, due/clock, actual single
delivery/no duplicate, provider remains Fish, no public/private legacy members or
old types, actual A12 backend field readonly and single real Fish.

Compile-only legacy probes: LegacyBook (A12), LegacyHost (A23), LegacyFacade
(A24): same real prior signature existed; compile failure must be CS1061 for
FallbackToReference, not failure because the product is broken. LegacyResult and
LegacyStatus use old actual public types; CS0246 precisely at the removed type.
Each probe separately restores/builds, then actual candidate positive A23/A24
and real core builds are the positive compile controls. No fake facade or scheduler.

Source audit examines actual candidate changed files, deleted types, included
compiled core source and references; no active runtime fallback in A12/A23/A24.
D01 Reference factory/pinned historical link and D03 existing world driver/test
migration are deliberately not D02 acceptance. Original T04 two-sided red files,
M1 history, C00 gate retained by hashes. No performance/GC, no D01/D03 rollout,
no T04 product pass. No tests executed before the source freeze.
