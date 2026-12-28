# ST-A01 independent typed static A17 consumer

The real A17 assembly, actual `StaticZoneBatch` delegate, public `IStaticZoneTransitionConsumer` and recorder are the only paths tested. Verify each scalar of complete observer/key/version and ordered old/new zones after overwriting the entire borrowed span; verify distinct epoch/scene/local identities, all legal zone pairs, zero and maximum version, prevalidation of an illegal second element including equal-zone bad keys/invalid enums, observer and version guards, and read-only recorder. Dynamic legacy A17 is exercised independently; this does not test A02 watermarks, A03 initialization, A04 association, A05 failure/reconcile, world/provider/T04 or performance.

Run on pinned detached worktree after candidate patch:
`python3 Experiments/AOI/WorldSpatialV1/tests/Independent/StaticV2/A01/VerifyA01.py --root <detached> --product-patch <frozen ST-A01.patch> --evidence <new outside directory>`

Four exact compiler negatives are real external source using the public actual assembly (positive control build succeeds). Two isolated real mutants, partial batch delivery and dropped epoch, execute unchanged normal consumer and must fail their precise label exit1; other failures exit5. No synthetic failure switch. Input values represent already-published batches supplied by host; no fake product state, no business/resource behavior.
