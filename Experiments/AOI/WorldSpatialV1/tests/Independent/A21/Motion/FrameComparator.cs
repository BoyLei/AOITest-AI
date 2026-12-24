using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.World;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>把真实 A21 逐帧公开读值与独立真值逐项比较，并核对回调净差组合与诊断计数。</summary>
internal static class FrameComparator
{
    public static void Compare(
        WorldFrameReadout actual,
        ModelFrame expected,
        ModelFrame? previous,
        string tag,
        CompareState state)
    {
        CompareMeta(actual, expected, tag);
        CompareEntities(actual, expected, tag, state);
        CompareObservers(actual, expected, tag);
        CompareBuckets(actual, expected, tag);
        CompareCallbacks(actual, expected, previous, tag);
        CompareDiagnostics(actual, expected, tag);
    }

    private static void CompareMeta(WorldFrameReadout actual, ModelFrame expected, string tag)
    {
        string id = tag + "META";
        Suite.Equal(expected.Index, actual.Index, id, "frame index");
        Suite.Equal(expected.Tick, actual.Tick, id, "frame tick");
        Suite.Equal(expected.Kind, actual.Kind, id, "frame kind");
        Suite.Equal(expected.TickStatus, actual.TickStatus, id, "tick status");
        Suite.Equal(expected.VersionBefore, actual.VersionBefore, id, "version before");
        Suite.Equal(expected.VersionAfter, actual.VersionAfter, id, "version after");
        foreach (WorldOpReadout op in actual.Operations)
        {
            Suite.Equal(expected.VersionBefore, op.VersionAfter, id + ".OP.OLD", "operation did not publish: " + op.Kind);
        }
    }

    private static void CompareDiagnostics(WorldFrameReadout actual, ModelFrame expected, string tag)
    {
        WorldDiagnosticsReadout diagnostics = actual.Diagnostics;
        string id = tag + "DIAG";
        Suite.Equal(expected.PoseOnlySampleCount, diagnostics.PoseOnlySampleCount, id, "pose only samples");
        Suite.Equal(expected.ProcessedDueCount, diagnostics.ProcessedDueCount, id, "processed due");
        Suite.Equal(expected.BoundaryPredictionCount, diagnostics.BoundaryPredictionCount, id, "boundary predictions");
        Suite.Equal(expected.IssuedCertificateCount, diagnostics.IssuedCertificateCount, id, "issued certificates");
        Suite.Equal(expected.RebuildCount, diagnostics.RebuildCount, id, "rebuilds");
        Suite.Equal(0L, diagnostics.RejectedDue, id, "rejected due");
        Suite.Equal(0L, diagnostics.PublishFailures, id, "publish failures");
        Suite.Equal(0L, diagnostics.ObserverSyncFailures, id, "observer sync failures");
        Suite.Equal(0L, diagnostics.PrecisionBodyDirtyWriteCount, id, "precision dirty writes");
        Suite.Equal(expected.ProviderKind, diagnostics.ProviderKind, id, "provider kind");
        Suite.Equal(expected.Tick, diagnostics.NowTick, id, "now tick");
        Suite.True(diagnostics.ProviderId.Length > 0, id + ".PROVIDERID", "provider id recorded");
        if (expected.ProviderKind == "Reference")
        {
            Suite.Equal("reference-deadline-m1", diagnostics.ProviderId, id, "reference provider id");
        }
        else
        {
            Suite.True(
                diagnostics.ProviderId.StartsWith("fishmmo", StringComparison.Ordinal) &&
                diagnostics.ProviderId != "reference-deadline-m1",
                id + ".PROVIDERID",
                "fishmmo provider id distinct: " + diagnostics.ProviderId);
        }
    }

    private static void CompareEntities(WorldFrameReadout actual, ModelFrame expected, string tag, CompareState state)
    {
        string id = tag + "ENTITIES";
        List<string> actualKeys = new List<string>();
        for (int index = 0; index < actual.Entities.Length; index++)
        {
            actualKeys.Add(actual.Entities[index].Key);
        }

        Suite.Equal(expected.EntityKeys.Length, actualKeys.Count, id, "entity count");
        for (int index = 0; index < expected.EntityKeys.Length; index++)
        {
            string key = expected.EntityKeys[index];
            Suite.Equal(key, actualKeys[index], id + ".ORDER", "entity key order");
            WorldEntityReadout entity = actual.Entities[index];
            ModelEntityState expectedEntity = expected.Entities[key];
            CompareEntity(entity, expectedEntity, tag + "E[" + key + "].", expected.FallbackThisFrame, state);
            state.PreviousHasAppointment[key] = entity.HasAppointment;
            state.PreviousDueTick[key] = entity.HasAppointment ? entity.AppointmentDueTick : 0;
            state.PreviousMotionRevision[key] = entity.HasAppointment ? entity.AppointmentMotionRevision : 0;
        }
    }

    private static void CompareEntity(
        WorldEntityReadout entity,
        ModelEntityState expected,
        string tag,
        bool fallbackThisFrame,
        CompareState state)
    {
        string id = tag + "STATE";
        Suite.Equal(expected.Present, entity.Present, id, "present");
        Suite.Equal(expected.Route, entity.Route, id, "route");
        Suite.True(TruthGeometry.SetEquals(expected.Cells, entity.RegisteredCells), id + ".CELLS",
            "registered cells expected=" + string.Join(";", expected.Cells) + " actual=" + string.Join(";", entity.RegisteredCells));
        if (!expected.Present)
        {
            return;
        }

        Suite.Near(expected.X, entity.X, id, "x");
        Suite.Near(expected.Y, entity.Y, id, "y");
        Suite.Near(expected.Z, entity.Z, id, "z");
        Suite.True(RotationEquals(expected.Orientation, entity.Orientation), id + ".ROT", "orientation");
        Suite.True(ShapeEquals(expected.Shape, entity.Shape), id + ".SHAPE", "shape");
        Suite.Equal(expected.PoseVersion, entity.PoseVersion, id, "pose version");
        Suite.Equal(expected.ShapeVersion, entity.ShapeVersion, id, "shape version");
        Suite.Equal(expected.HasPlan, entity.HasPlan, id, "has plan");
        if (expected.HasPlan)
        {
            Suite.True(PlanEquals(expected.Plan, entity.Plan), id + ".PLAN", "plan");
        }

        Suite.Equal(expected.HasCertificate, entity.HasCertificate, id, "has certificate");
        if (expected.HasCertificate)
        {
            Suite.Equal(expected.IssuedTick, entity.Certificate.IssuedTick, id + ".CERT", "certificate issued tick");
            Suite.Equal(expected.ExpiresTick, entity.Certificate.ExpiresTick, id + ".CERT", "certificate expires tick");
            Suite.Equal(expected.EffectiveHorizonTicks, entity.Certificate.EffectiveHorizonTicks, id + ".CERT", "certificate horizon");
            Suite.Equal(expected.CertificatePlanRevision, entity.Certificate.Plan.Revision, id + ".CERT", "certificate plan revision");
            Suite.True(entity.Certificate.ReservationRevision > 0, id + ".CERT", "certificate reservation revision positive");
        }

        Suite.Equal(expected.HasAppointment, entity.HasAppointment, id, "has appointment");
        if (expected.HasAppointment)
        {
            Suite.Equal(expected.AppointmentDueTick, entity.AppointmentDueTick, id + ".APPT", "appointment due tick");
            Suite.Equal(expected.AppointmentMotionRevision, entity.AppointmentMotionRevision, id + ".APPT", "appointment motion revision");
            Suite.True(entity.AppointmentRevision > 0, id + ".APPT", "appointment revision positive");
            CheckAppointmentRevision(entity, entity.Key, tag, fallbackThisFrame, state);
        }
    }

    private static void CheckAppointmentRevision(
        WorldEntityReadout entity,
        string key,
        string tag,
        bool fallbackThisFrame,
        CompareState state)
    {
        long lastRevision = state.LastAppointmentRevision.TryGetValue(key, out long seen) ? seen : 0;
        bool previouslyHas = state.PreviousHasAppointment.TryGetValue(key, out bool has) && has;
        long previousDue = state.PreviousDueTick.TryGetValue(key, out long due) ? due : 0;
        long previousMotion = state.PreviousMotionRevision.TryGetValue(key, out long motion) ? motion : 0;
        bool rearmed = !previouslyHas || previousDue != entity.AppointmentDueTick ||
            previousMotion != entity.AppointmentMotionRevision || fallbackThisFrame;
        string id = tag + "E[" + key + "].APPTREV";
        if (rearmed)
        {
            Suite.True(entity.AppointmentRevision > lastRevision, id,
                "rearmed appointment revision must advance: before=" + lastRevision + " after=" + entity.AppointmentRevision);
        }
        else
        {
            Suite.Equal(lastRevision, entity.AppointmentRevision, id, "kept appointment revision");
        }

        state.LastAppointmentRevision[key] = entity.AppointmentRevision;
    }

    private static bool RotationEquals(Rotation left, Rotation right)
    {
        return Math.Abs(left.X - right.X) <= 1e-9 && Math.Abs(left.Y - right.Y) <= 1e-9 &&
            Math.Abs(left.Z - right.Z) <= 1e-9 && Math.Abs(left.W - right.W) <= 1e-9;
    }

    private static bool ShapeEquals(ShapeConfig left, ShapeConfig right)
    {
        return left.Kind == right.Kind && PositionEquals(left.LocalCenter, right.LocalCenter) &&
            PositionEquals(left.Size, right.Size) && Math.Abs(left.Radius - right.Radius) <= 1e-9 &&
            Math.Abs(left.Height - right.Height) <= 1e-9;
    }

    private static bool PlanEquals(MotionPlan left, MotionPlan right)
    {
        return PositionEquals(left.VelocityPerSecond, right.VelocityPerSecond) &&
            left.ValidUntilTick == right.ValidUntilTick && left.Revision == right.Revision && left.Trust == right.Trust;
    }

    private static bool PositionEquals(Position left, Position right)
    {
        return Math.Abs(left.X - right.X) <= 1e-9 && Math.Abs(left.Y - right.Y) <= 1e-9 &&
            Math.Abs(left.Z - right.Z) <= 1e-9;
    }

    private static void CompareObservers(WorldFrameReadout actual, ModelFrame expected, string tag)
    {
        string id = tag + "OBS";
        Suite.Equal(expected.ObserverKeys.Length, actual.Observers.Length, id, "observer count");
        for (int index = 0; index < expected.ObserverKeys.Length; index++)
        {
            string observerKey = expected.ObserverKeys[index];
            WorldObserverReadout observer = actual.Observers[index];
            Suite.Equal(observerKey, observer.Key, id + ".ORDER", "observer key order");
            Suite.True(observer.Valid, id, "observer valid " + observerKey);
            Dictionary<string, Zone> expectedZones = expected.Zones[observerKey];
            Suite.Equal(expected.EntityKeys.Length, observer.Zones.Length, id, "zone row length");
            Dictionary<string, Zone> actualZones = new Dictionary<string, Zone>(StringComparer.Ordinal);
            for (int e = 0; e < observer.Zones.Length; e++)
            {
                string entry = observer.Zones[e];
                int split = entry.IndexOf('=');
                Suite.True(split > 0, id + ".FORMAT", "zone entry format " + entry);
                string key = entry.Substring(0, split);
                Zone zone = ParseZone(entry.Substring(split + 1), id);
                Suite.True(actualZones.TryAdd(key, zone), id, "duplicate zone key " + key);
            }

            Suite.Equal(expectedZones.Count, actualZones.Count, id + ".COUNT", "zone map size");
            for (int e = 0; e < expected.EntityKeys.Length; e++)
            {
                string entityKey = expected.EntityKeys[e];
                Suite.True(actualZones.TryGetValue(entityKey, out Zone actualZone), id + ".MISSING", "missing zone " + entityKey);
                Suite.Equal(expectedZones[entityKey], actualZone, id + ".ZONE", "zone " + observerKey + "/" + entityKey);
            }

            for (int r = 0; r < observer.ReducedZones.Length; r++)
            {
                string reducedEntry = observer.ReducedZones[r];
                int reducedSplit = reducedEntry.IndexOf('=');
                Suite.True(reducedSplit > 0, id + ".RFMT", "reduced zone format " + reducedEntry);
                string reducedKey = reducedEntry.Substring(0, reducedSplit);
                if (expectedZones.TryGetValue(reducedKey, out Zone reducedExpected) && reducedExpected != Zone.NotFound)
                {
                    Suite.Equal(reducedExpected.ToString(), reducedEntry.Substring(reducedSplit + 1), id + ".REDUCED",
                        "reduced zone " + reducedKey);
                }
            }
            List<string> visible = new List<string>();
            List<string> preload = new List<string>();
            for (int e = 0; e < expected.EntityKeys.Length; e++)
            {
                string entityKey = expected.EntityKeys[e];
                Zone zone = expectedZones[entityKey];
                if (zone == Zone.Visible)
                {
                    visible.Add(entityKey);
                }
                else if (zone == Zone.Preload)
                {
                    preload.Add(entityKey);
                }
            }

            Suite.True(TruthGeometry.SetEquals(visible, observer.Visible), id + ".VISIBLE", "visible list " + observerKey);
            Suite.True(TruthGeometry.SetEquals(preload, observer.Preload), id + ".PRELOAD", "preload list " + observerKey);
        }
    }

    private static void CompareBuckets(WorldFrameReadout actual, ModelFrame expected, string tag)
    {
        string id = tag + "BUCKETS";
        for (int index = 0; index < actual.Buckets.Length; index++)
        {
            WorldBucketReadout bucket = actual.Buckets[index];
            GridCell cell = ParseCell(bucket.Cell, id);
            Suite.True(expected.Buckets.TryGetValue(cell, out HashSet<string>? members), id + ".UNEXPECTED",
                "unexpected bucket cell " + bucket.Cell);
            Suite.True(TruthGeometry.SetEquals(members!, bucket.Members), id + ".MEMBERS", "bucket members " + bucket.Cell);
        }

        foreach (KeyValuePair<GridCell, HashSet<string>> pair in expected.Buckets)
        {
            if (pair.Value.Count == 0)
            {
                continue;
            }

            string cellText = CellText(pair.Key);
            bool found = false;
            for (int index = 0; index < actual.Buckets.Length; index++)
            {
                if (actual.Buckets[index].Cell == cellText)
                {
                    found = true;
                    break;
                }
            }

            Suite.True(found, id + ".MISSINGCELL", "missing nonempty bucket " + cellText);
        }
    }

    private static string CellText(GridCell cell)
    {
        return "Coarse:" + cell.X.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" +
            cell.Z.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static GridCell ParseCell(string text, string id)
    {
        string[] parts = text.Split(':');
        Suite.True(parts.Length == 3 && parts[0] == "Coarse", id + ".CELLFORMAT", "bucket cell format " + text);
        return new GridCell(int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture));
    }

    private static Zone ParseZone(string text, string id)
    {
        if (text == "NotFound")
        {
            return Zone.NotFound;
        }

        if (text == "Hidden")
        {
            return Zone.Hidden;
        }

        if (text == "Preload")
        {
            return Zone.Preload;
        }

        if (text == "Visible")
        {
            return Zone.Visible;
        }

        throw new MotionAssertionException(id + ".ZONEFORMAT", "unknown zone " + text);
    }

    private static string ZoneName(Zone zone)
    {
        return zone.ToString();
    }

    private static void CompareCallbacks(WorldFrameReadout actual, ModelFrame expected, ModelFrame? previous, string tag)
    {
        string id = tag + "CB";
        if (previous == null)
        {
            // 首订直接建立当前区带，不追发建立订阅之前的历史事件。
            Suite.Equal(0, actual.Callbacks.Length, id + ".INITIAL", "new observer baseline has no initial net");
            return;
        }
        HashSet<string> notifiedObservers = new(StringComparer.Ordinal);
        Dictionary<string, Dictionary<string, string>> working = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        for (int o = 0; o < expected.ObserverKeys.Length; o++)
        {
            string observerKey = expected.ObserverKeys[o];
            Dictionary<string, string> next = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int e = 0; e < expected.EntityKeys.Length; e++)
            {
                string entityKey = expected.EntityKeys[e];
                string baseline = "Hidden";
                if (previous != null && previous.CallbackZones.TryGetValue(observerKey, out Dictionary<string, Zone>? row) &&
                    row.TryGetValue(entityKey, out Zone prior))
                {
                    baseline = ZoneName(prior);
                }

                next[entityKey] = baseline;
            }

            working[observerKey] = next;
        }

        long lastVersion = expected.VersionBefore;
        for (int c = 0; c < actual.Callbacks.Length; c++)
        {
            WorldCallbackRecord record = actual.Callbacks[c];
            Suite.Equal(expected.Tick, record.FrameTick, id + ".TICK", "callback frame tick");
            Suite.Equal(expected.Index, record.FrameIndex, id + ".INDEX", "callback frame index");
            Suite.True(working.TryGetValue(record.ObserverKey, out Dictionary<string, string>? dict), id + ".OBS",
                "callback observer unknown " + record.ObserverKey);
            Suite.True(record.Version > expected.VersionBefore && record.Version <= expected.VersionAfter, id + ".RANGE",
                "callback version out of frame range " + record.Version);
            Suite.True(record.Version >= lastVersion, id + ".ORDER", "callback versions must be nondecreasing");
            Suite.True(notifiedObservers.Add(record.ObserverKey), id + ".ONCE", "one batch per observer per commit");
            lastVersion = record.Version;
            Suite.True(record.Changes.Length > 0, id + ".EMPTY", "callback with empty changes");
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int k = 0; k < record.Changes.Length; k++)
            {
                WorldZoneChangeReadout change = record.Changes[k];
                Suite.True(seen.Add(change.Entity), id + ".DUP", "duplicate entity in callback " + change.Entity);
                Suite.True(dict!.TryGetValue(change.Entity, out string? current), id + ".ENTITY", "callback entity unknown " + change.Entity);
                Suite.Equal(current!, change.OldZone, id + ".OLD", "callback old zone " + change.Entity);
                Suite.True(change.NewZone != change.OldZone, id + ".NET", "callback non-net change " + change.Entity);
                Suite.True(change.NewZone == "Visible" || change.NewZone == "Preload" || change.NewZone == "Hidden",
                    id + ".NEW", "callback new zone " + change.NewZone);
                dict![change.Entity] = change.NewZone;
            }
        }

        for (int o = 0; o < expected.ObserverKeys.Length; o++)
        {
            string observerKey = expected.ObserverKeys[o];
            for (int e = 0; e < expected.EntityKeys.Length; e++)
            {
                string entityKey = expected.EntityKeys[e];
                string target = ZoneName(expected.CallbackZones[observerKey][entityKey]);
                Suite.Equal(target, working[observerKey][entityKey], id + ".FINAL", "callback composed zone " + observerKey + "/" + entityKey);
            }
        }
    }
}
