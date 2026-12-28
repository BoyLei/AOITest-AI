# P05 independently executable control cases

V3 P05 efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726. Base 7c31712c04f2b516e201000c0d078f436c3e5ecf.
* Fresh real Fish public world for each Tick, CommitPending, AbortPending,
  Dispose, Changed add/remove × real acceptance/prepare.
* Tick backward, same, actual future native due all Reentrant before any
  consumption; CommitPending compatibility unchanged (not a baseline red).
* Abort/Dispose/add/remove precise InvalidOperationException caught, ordinary
  old snapshot (single/batch V/U, buckets, real ticket, clock/version, static,
  pending and reserved ID) unchanged. Actual ordinary batch publishes once,
  no ghost next batch; event listener effects verified by real notification.
* Same four throwing controls × two phases: rethrow actual guard exception,
  acceptance fails only current operation, prepare drops this batch and allows
  same-time ordinary re-submit. Old publication/physical ticket remains.
* Normal Idle controls, ordinary Changed Tick/Commit/Abort/next-batch writes,
  same-observer captured listener list, deferred Dispose across two observers
  and two listeners, four actual overlapping Changed/external classifier
  controls. No P02, P06, late transaction, performance, allocation or A22.
* Same-source old-base matrix is a genuine product negative; each world is
  independent, one-shot classifier avoids recursive old Tick. Distinguish
  expected old destructive behavior from assertion presence, and CommitPending
  already compliant. No Reference fallback: verify actual public A24 type
  lacks old method; C08 health source guard not changed/repeated.
