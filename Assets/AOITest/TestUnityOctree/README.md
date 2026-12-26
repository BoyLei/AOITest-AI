# UnityOctree | AOITest
- Pinned upstream: bbc473571c8a0879024077a928ca658a52ecbd99; BSD-2-Clause; original license: Vendor/LICENCE.
- The verified point-octree sources are exact copies of the isolated Unity fixture. This adapter is new, with registration before scene load and without dependencies on any main project.
- Build snapshots Unity Bounds and indexes their centers. Query expands by maximum half-diagonal and then filters with Bounds.Intersects, including touching edges. Handles are 0-based input indices; output order is unspecified. Caller owns the result list; Query clears it.
- This is a conservative comparison, not an optimized BVH replacement: one very large body increases every query radius, and invalid/huge snapshots fall back to a linear answer. Run all candidates on identical inputs and distinguish index build cost from query cost. Single-thread experiment, no shared tree between threads.
- Previous Mac Unity 2022.3.62f3c1 verified the upstream point query (52 assertions); the new Bounds adapter requires AOITest integration validation separately.
