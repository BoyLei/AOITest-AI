# X08 current evidence closure

This is a read-only evidence gate for the approved V3 T04/T06 contract and the
later approved FishMMO-only implementation. It leaves the historical P00–P05
runner, its manifests and the old failure evidence untouched. It never starts
a workload, benchmark, compiler, or game.

Run on Python 3.10+ from the exact coordinator-approved integrated target
2eaf3451180c50e2f0629250fdf136d9eb2eb6ad (tree
9aac0e36ee02de6f452ee3fbbc5ac65d9e48af23)
or a descendant adding only the explicitly listed X08/Z03 gate tools.

Fetch the original reviewed diagnostic objects from their independent public
feature refs if they are not already present. The L02 source commit was
cherry-picked into the target, so its original object is not necessarily an
ancestor of the target:

    git fetch --no-tags origin refs/heads/cards/aoi-c2/X07-structural-proof-20261224 refs/heads/cards/aoi-c2/ST-L02-structure-20261224


    python3 Experiments/AOI/WorldSpatialV1/tests/Independent/T04T06/X08/VerifyX08.py --repo PATH --plan ORIGINAL_V3 --evidence COMMON_EVIDENCE --extra ORIGINAL_EVIDENCE_ROOT --a24 A24_RAW_DIRECTORY --r0 R0_RAW_DIRECTORY --x07 X07_RAW_DIRECTORY --l02 L02_RAW_DIRECTORY

- ORIGINAL_V3 is the actual 46,441-byte approved plan with SHA-256
  efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726.
- COMMON_EVIDENCE is the existing V2 evidence directory, containing
  manifest-v2.json, accepted-commit-delta-v3.json, final-product-156.sha256
  and their real raw files. ORIGINAL_EVIDENCE_ROOT contains the named
  supplemental original files at their existing relative locations; it
  defaults to the parent of COMMON_EVIDENCE. Do not regenerate raw files.
- A24 and R0 directories are their original byte-verified archives, not new
  builds. Next to the A24 directory, the original A24-original-631.stdout.jsonl
  is read by its exact historical SHA and all original label occurrences are
  checked against the complete current 645 raw rows. The original 631 comparison
  receipt, 15 exact atomic labels, classifier witness, physical source
  mapping and actual individual binaries remain separate evidence. R0 retains 381 actual assertions,
  24 producer identities and 23 actual loaded module identities.
- All prior exact execution/source closures and actual consumer DLL receipts
  are individually checked. The four A21 tests built against the prior
  159-leaf closure; the accepted delta added only WorldSpatial.A21.csproj
  test support. Their original binaries are not represented as a rebuild of
  the new test project. The historical 156 core product bytes remain fixed
  at the independently exercised 1d baseline. In the final target the actual
  31 guarded X07 product paths and their two independently reviewed L02
  copy-counter overlays are verified against the frozen Git identities and
  physical checkout bytes, including the actual 157-source diagnostic closure.
  The original ordinary Release proof (31 effective sources; two additional
  effective copy leaves unchanged; 21 probe-free DLLs) supplies the transitive
  ordinary-build equivalence, never an assertion that historical DLLs were
  compiled from the newly instrumented target.
- X07 requires the non-author reviewed immutable evidence manifest, actual
  baseline/candidate structural matrix, two precise physical mutant failures
  and ordinary Release no-probe evidence. A missing independent signature
  remains BLOCKED. The gate never substitutes a user flag for that review.
  The actual X07 non-author review binds manifest
  e7ef0660ae7c04fb9907edd387082d57d3b7a558794d8c4384fcefb69bb2d458
  inside the 64-item original evidence archive, and the L02 independent
  review binds original manifest
  9a4a7963eec4650717bdffef0e807c47b26502c3858bc67a97526f38d292854c
  and independent machine review f498324142ecc3cb23622237ab385b7ab384f6695eb6266570b921011838879d.
  It checks frozen v2 positive and mutant historical raw receipts and separately
  rebuilt ordinary Release DLL evidence. The final leftover mutant test bin
  must never be used as restored candidate output. The diagnostics-only
  historical tree is independent of the accepted core product checkout.
- The verified case IDs include actual T04/T06 integration evidence, the
  separately executed legacy A21/A23/A24/R0 entries and X07. DensePose
  independent review binds frozen patch
  9fb63ced959ffddec17cf96038fa0ea795fa1930fa00fa5b43e9f4c67890ddd4.
  Existing common evidence manifest V2 and accepted delta V3 are identified
  by the exact hashes in the gate.
  Separate static-only Z03 and scale C11 groups are not re-executed or
  incorrectly imposed as extra X08 prerequisites.

The last JSONL row contains card=X08, status, acceptedCommit, the original
plan/core/common V2/accepted-delta V3 hashes, precise current target Git
identity and ordinaryReleaseEquivalence object, verified IDs, pending reasons
and worldExecuted=false. Exit 2 / BLOCKED means no acceptance; exit 0
requires every listed mandatory case and the reviewed X07 actual evidence.
Never replace the source gate with a handwritten status or fabricate a
cross-platform common build. Private evidence paths and the original plan
remain outside the public repository.
