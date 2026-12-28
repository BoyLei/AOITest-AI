# ST-G05 independent nonrectangular coarse static grid oracle

Actual StaticObservers and Contracts projects only. External IViewFootprint inputs are unions of closed rectangles, an explicit mixed classifier and a throwing classifier. L and ring shapes use independent expected grid-index sets and world rectangle formulas for 8/16m, with negative offsets, exact closed boundaries and holes. Explicit Outside excluded; Boundary, Inside and unknown retained. Test caller-owned set reuse, stale-content removal, empty after rejected input or exact propagated exception, null classifier, signed boundaries, overflowing boxes and candidate count. No world/observer/host/provider, no precision/Y work or performance. The product's actual TryResolveRegion contains no allocation of a destination HashSet; no allocation benchmark.

Run in an isolated detached db769263 worktree with the exact approved G05 patch already applied:
    python3 tests/Independent/StaticV2/G05/VerifyG05.py --root <worktree> --product-patch <frozen ST-G05.patch> --evidence <new directory outside worktree>

The normal consumer first passes 193 assertions; two separately copied actual product mutants (ignore Outside, pass 8m to classification regardless of actual width) compile real project, must fail first at N-G05.OUTSIDE and N-G05.WIDTH respectively, exit1; no mutant flag in consumer, and all nonmutated product and consumer files SHA-identical. The runner checks actual DLL loaded by consumer as well.
