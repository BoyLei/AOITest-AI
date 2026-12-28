# Growth C09 independent actual host fixtures

Scope: no production edits. True A23 and A24 via separate consumer projects;
reuse unchanged C08 Probe.cs only for reporter, options, actual field/receipt
observation. Every fixture runs FishMMO only. No benchmark or allocation
measurement.

From repo root:
    F=Experiments/AOI/WorldSpatialV1/tests/Independent/T04C09
    dotnet build "$F/A23/Independent.csproj" -c Release -m:1 --configfile "$F/NuGet.Config"
    dotnet "$F/A23/bin/Release/net10.0/WorldSpatial.C09.A23.Independent.dll" all-safe
    dotnet build "$F/A24/Independent.csproj" -c Release -m:1 --configfile "$F/NuGet.Config"
    dotnet "$F/A24/bin/Release/net10.0/WorldSpatial.C09.A24.Independent.dll" all-safe

Groups selectable: capacity, trajectory, exhaustion, identity. Unknown/empty
selection exits 2. all-safe runs all four small groups. Every assertion label
includes A23/A24 and P1/P2/N2/N3. No global product test symbol.

* P1: capacity=2, eight accepted real entities from x=7.1, z=4, box width1,
  vx=5m/s, expiry from leading edge (7.1+0.5 to8) =80ms. True certificate
  and physical native receipt including slot, generation, revision, epoch,
  owner and due for every entity, zero failures, same provider and wheel.
* P2: continuously write x(t)=7.1+0.005t at40/79/80/100/120/160/200/240/280/320ms.
  Before80 all original certificates/physical receipts remain, no early due.
  A23 immediate Tick then coordinate sample: at80 actual due count +8.
  A24 samples staged before same-tick Tick: at80 true recheck +8,
  old physical tickets retired, all eight real new certificates and tickets,
  independent old-due count 0 (new input handles actual boundary first;
  not a duplicate due requirement). Actual B closed cell walk at nonexact
  boundary points; published destination cell membership and single east
  observer enter per entity; no requirement to remove conservative old A
  while it overlaps; zero AppointmentFailures and same wheel across track.
* N1: separate disposable worktree mutation, real A11 TrySchedule valid
  owner path fails if owners.Count >=2, mimics original cap2 fixed-hint
  policy even though C08 actual reserve increased. Run only capacity
  against mutated true consumer, expected first two actual tickets and
  six later missing, both all-counts false and zero-failure false. Keep
  each original raw negative, source mutation diff, restore source hash.
  Not historical complete binary, not fake scheduler or result. No mutation
  in canonical or positive independent source.
* N2: in test only set real EntityDueBook appointmentSequence=long.MaxValue
  after first live physical receipt; real second SetMotion issues certificate
  candidate but true Arm fails. Assert exact one AppointmentFailures, revoked
  new certificate/no ticket, old unrelated physical ticket remains, ordinary
  next sample really rechecks, same provider. No claim of late T04 rollback.
* N3: real Remove/rebirth same slot higher generation; old native ticket
  cancellation returns false, fresh ticket physical, old handle and invalid
  pose/shape rejected, committed snapshot/version/receipt unchanged; same
  provider. A23 invalid shape via Add, A24 via SetShape.

Report original fixture red separately if a test oracle needed correction;
do not treat proof or physical capacity alone as performance evidence.
