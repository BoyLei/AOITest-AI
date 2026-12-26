# ST-V01 independent V / preload-only U classifier

Actual StaticObservers and Contracts projects only. Independent two-footprint L and ring input at 8/16m and signed origins, true grid rectangles passed twice to separate real IViewFootprint callbacks; expected V=24/U=21 from hand-derived integer cell sets, 4 holes not filled, overlap goes V. Partial/complete/disjoint/empty cases, closed boundaries, caller preallocated separate scratch capacity retained after reuse, invalid/exception cases empty both outputs, null/alias rejects before mutating caller sets. No fake world, no V02 revision or subscriber integration, no performance.

Run an isolated detached 8014788 worktree with the exact frozen V01 product patch applied:
    python3 tests/Independent/StaticV2/V01/VerifyV01.py --root <worktree> --product-patch <frozen ST-V01.patch> --evidence <new directory outside worktree>

Normal same independent consumer 172 assertions, actual source mutants separately reverse priority and omit subtraction, both real builds must fail exact N-V01 first error. Frozen product and other sources unchanged, actual loaded DLL verified.
