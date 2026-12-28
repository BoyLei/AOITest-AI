# ST-C01 independent contract consumer
Scope: test solely the C01 identity migration defined by frozen static V3 plan. Product is not created/modified by this suite; no provider, scene loading, liveness lookup, T04 or performance. `StaticKey` must come from the actual Contracts assembly while retaining its original fully qualified type name; old IAoiWorld/Values sources and all original dynamic calls are checked. 0/negative scene/local identifiers remain representable; default is structurally invalid, not a test of a registered/expired world key.

Run after candidate C01 product source is independently verified/applied to a detached `fbe6a65` tree. From WorldSpatialV1:
```sh
python3 tests/Independent/StaticV2/C01/VerifyC01.py --root "$I" --evidence "$E"
```
(E) must be a new path outside the candidate. SDK .NET10; the runner uses repository A23/R0 offline NuGet.Config and explicit References to Contracts only. Positive runtime identity checks and legacy API consumer compilation exit0; five deliberate test-side equality misreports exit1 at named N-C01 labels (no product patch); four real isolated bad C# conversions/calls compile exit1 only at named source line/expected CS diagnostic, after identical project compiles normally with the negative symbol unset. A failure to locate StaticKey or unrelated build error does not count as a negative hit. Evidence retains command, outputs, exits, frozen files and exact contract assembly SHA; product/old test files stay intact.
