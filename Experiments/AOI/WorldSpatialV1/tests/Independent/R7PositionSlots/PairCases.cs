using System;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;

/// <summary>验证位置合段、物理行预留、删除重建与回调跨批隔离。</summary>
internal static class PairCases
{
    private static readonly ShapeConfig small = new(ShapeKind.Sphere, default, default, 0.35, 0);
    private static Position P(int x) => new(x, 1, 3);

    private static PublicAoiWorld Open(int session, bool prediction) =>
        new(new WorldSession(711, session), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions
            {
                Layer = IndexLayer.Coarse, CellWidth = 8, Capacity = 16, FishSpokes = 256,
                SafetyMargin = 0.25, PredictionEnabled = prediction, PredictionLimitTicks = 180,
                VisibleTicks = 180, PreloadTicks = 180, ExternalTicks = 180
            });

    private static void Need(bool ok, string label)
    {
        if (!ok)
        {
            throw new InvalidOperationException("PairCases " + label);
        }
    }

    private static void Move(PublicAoiWorld w, EntityHandle h, int x) =>
        Need(w.SetPosition(h, P(x)) == WriteStatus.Queued, "position " + x);

    private static void Pending(PublicAoiWorld w, int count) =>
        Need(w.PendingStagedCount == count && w.Diagnostics.QueuedWriteCount == count, "pending " + count);

    private static void Publish(PublicAoiWorld w, long tick)
    {
        long prior = w.PublishedVersion;
        TickStatus status = w.Tick(tick);
        if (w.CallbackFailures.Count != 0)
        {
            throw new InvalidOperationException("PairCases callback " + w.CallbackFailures[0]);
        }
        Need(status == TickStatus.Published && w.NowTick == tick && w.PublishedVersion == prior + 1, "tick " + tick);
        Need(w.Diagnostics.DenseRemapFailureCount == 0 && w.Diagnostics.ActiveCallbackLeaseCount == 0
            && w.PublishFailures == 0 && w.ObserverSyncFailures == 0, "commit invariants");
    }

    private static void State(PublicAoiWorld w, EntityHandle h, int x, long pose)
    {
        Need(w.TryGetPublishedEntity(h, out HostEntitySnapshot s) && s.Entity == h
            && s.X == x && s.Y == 1 && s.Z == 3 && s.PoseVersion == pose && s.Shape == small
            && !s.HasPlan && !s.HasCertificate && !w.TryGetAppointment(h, out _), "state " + x + "/" + pose);
        EntityHandle[] members = new EntityHandle[4];
        ReadCount read = w.ReadPublishedCell(new CellKey(IndexLayer.Coarse, x / 8, 0), members);
        Need(read.Status == ReadStatus.Complete && Array.IndexOf(members, h, 0, read.Written) >= 0, "cell " + x);
        Console.WriteLine(FormattableString.Invariant(
            $"PAIR session={h.Owner.SessionId} tick={w.NowTick} v={w.PublishedVersion} h={h.Slot}/{h.Generation} x={s.X} pose={s.PoseVersion} reservation={s.ReservationRevision} cellCount={read.Written} pending={w.PendingStagedCount}"));
    }

    // 不依赖命令布局，直接读槽表中的预留行。
    private static int ReservedRow(PublicAoiWorld w, EntityHandle h)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object host = typeof(PublicAoiWorld).GetField("host", flags).GetValue(w);
        var movement = (MovementInputStore)host.GetType().GetField("movement", flags).GetValue(host);
        Need(movement.Handles.TryResolveRecordedRow(h, out int row), "missing reservation");
        return row;
    }

    private static void Mixed(int session, bool prediction)
    {
        using PublicAoiWorld w = Open(session, prediction);
        EntityHandle a = w.Create(101, P(3), small);
        EntityHandle b = w.Create(102, P(11), small);
        Need(a != default && b != default && a != b, "create");
        Publish(w, 10);

        Move(w, a, 4);
        Move(w, b, 12);
        Move(w, a, 5);
        Move(w, b, 13);
        MotionPlan plan = new(new Position(0.5, 0, 0), 2000, 1, MotionTrust.GuaranteedLinear);
        Need(w.SetMotion(a, plan) == WriteStatus.Queued, "motion");
        Move(w, a, 5);
        Need(w.InvalidateMotion(a) == WriteStatus.Queued, "invalidate");
        Move(w, a, 11);
        Move(w, b, 14);
        Move(w, a, 12);
        Pending(w, 10);
        State(w, a, 3, 1);
        State(w, b, 11, 1);
        Publish(w, 11);
        Pending(w, 0);
        State(w, a, 12, 6);
        State(w, b, 14, 4);
        Console.WriteLine(FormattableString.Invariant(
            $"PAIR mixed prediction={prediction} poseOnly={w.PoseOnlySampleCount} rechecks={w.RecheckCount} issued={w.IssuedCertificateCount}"));

        Move(w, a, 3);
        Move(w, b, 11);
        Move(w, a, 4);
        Need(w.StageRemove(b) == WriteStatus.Queued, "remove");
        Need(w.SetPosition(b, P(12)) == WriteStatus.InvalidHandle, "removed write");
        EntityHandle next = w.Create(102, P(19), small);
        Need(next != default && next.Slot == b.Slot && next.Generation > b.Generation, "generation");
        int row = ReservedRow(w, next);
        // 前面有两个不同位置段及一个移除，创建时只计三个物理槽。
        Need(row == w.Diagnostics.DenseRowCount + 3 && w.TryFindById(102, out EntityHandle old)
            && old == b && !w.TryGetPublishedEntity(next, out _), "physical reservation");
        Move(w, next, 20);
        Move(w, next, 21);
        Pending(w, 7);
        Publish(w, 12);
        Need(w.TryFindById(102, out EntityHandle found) && found == next && !w.TryGetPublishedEntity(b, out _)
            && !w.Diagnostics.TryGetDenseRow(b, out _) && w.Diagnostics.TryGetDenseRow(next, out _)
            && w.Diagnostics.DenseRowCount == 2, "new generation mapping");
        State(w, a, 4, 8);
        State(w, next, 21, 3);
        Console.WriteLine(FormattableString.Invariant($"PAIR reserved={row} rows={w.Diagnostics.DenseRowCount}"));

        Move(w, next, 12);
        Need(w.SetPosition(next, new Position(double.NaN, 0, 0)) == WriteStatus.InvalidInput
            && w.SetPosition(b, P(3)) == WriteStatus.InvalidHandle, "invalid input");
        Move(w, next, 13);
        Move(w, a, 6);
        Pending(w, 3);
        Need(w.Tick(12) == TickStatus.Unchanged && w.Tick(11) == TickStatus.Backwards, "retained batch");
        Pending(w, 3);
        w.AbortPending();
        Pending(w, 0);
        State(w, next, 21, 3);
        Move(w, a, 5);
        Move(w, next, 11);
        Move(w, a, 6);
        Pending(w, 3);
        Publish(w, 13);
        Pending(w, 0);
        State(w, a, 6, 10);
        State(w, next, 11, 4);
    }

    private static void CallbackBatch()
    {
        using PublicAoiWorld w = Open(3, true);
        EntityHandle h = w.Create(201, P(3), small);
        ObserverHandle observer = w.RegisterObserver(new ViewSpec(
            new ViewRect(0, 0, 7.9, 7.9), new ViewRect(-8, -8, 15.9, 15.9)));
        Publish(w, 20);
        Need(w.GetState(observer, h) == Zone.Visible, "initial view");
        int calls = 0;
        void OnChange(ObserverHandle who, long version, ReadOnlySpan<ZoneChange> changes)
        {
            calls++;
            Zone from = calls == 1 ? Zone.Visible : Zone.Preload;
            Zone to = calls == 1 ? Zone.Preload : Zone.Visible;
            Need(calls <= 2 && who == observer && version == w.PublishedVersion && changes.Length == 1
                && changes[0].Entity == h && changes[0].Old == from && changes[0].New == to
                && w.GetState(observer, h) == to, "net change");
            Pending(w, 0);
            if (calls == 1)
            {
                Move(w, h, 19);
                Move(w, h, 20);
                Need(w.Tick(22) == TickStatus.Reentrant, "callback reentry");
                Pending(w, 2);
                w.AbortPending();
                Pending(w, 0);
                Move(w, h, 4);
                Move(w, h, 5);
                Pending(w, 2);
                Need(changes[0].Entity == h && changes[0].New == to, "borrowed change after abort");
            }
            Console.WriteLine(FormattableString.Invariant($"PAIR callback={calls} v={version} {from}->{to} pending={w.PendingStagedCount}"));
        }
        w.Changed += OnChange;
        Move(w, h, 11);
        Move(w, h, 12);
        Publish(w, 21);
        Need(calls == 1, "first callback");
        Pending(w, 2);
        State(w, h, 12, 3);
        Publish(w, 22);
        Need(calls == 2 && w.Diagnostics.CallbackChangeCount == 2, "second callback");
        Pending(w, 0);
        State(w, h, 5, 5);
        w.Changed -= OnChange;
    }

    public static void Run()
    {
        Mixed(1, true);
        Mixed(2, false);
        CallbackBatch();
    }
}
