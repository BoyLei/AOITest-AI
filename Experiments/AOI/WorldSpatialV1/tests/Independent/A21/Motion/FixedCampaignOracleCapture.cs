using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>固定 campaign 真值引擎的帧末快照采集部分。</summary>
internal sealed partial class FixedCampaignOracle
{
    private ModelFrame CaptureFrame(int index, long tick, string kind, string tickStatus, long versionBefore)
    {
        string[] entityKeys = new string[entityList.Count];
        Dictionary<string, ModelEntityState> states = new Dictionary<string, ModelEntityState>(StringComparer.Ordinal);
        for (int i = 0; i < entityList.Count; i++)
        {
            ModelEntity entity = entityList[i];
            entityKeys[i] = entity.Key;
            states[entity.Key] = Snapshot(entity);
        }

        Array.Sort(entityKeys, StringComparer.Ordinal);
        string[] observerKeys = new string[observers.Count];
        observers.Keys.CopyTo(observerKeys, 0);
        Array.Sort(observerKeys, StringComparer.Ordinal);
        Dictionary<string, Dictionary<string, Zone>> zones = new Dictionary<string, Dictionary<string, Zone>>(StringComparer.Ordinal);
        Dictionary<string, Dictionary<string, Zone>> callbackZones = new Dictionary<string, Dictionary<string, Zone>>(StringComparer.Ordinal);
        for (int o = 0; o < observerKeys.Length; o++)
        {
            ModelObserver observer = observers[observerKeys[o]];
            Dictionary<string, Zone> zoneRow = new Dictionary<string, Zone>(StringComparer.Ordinal);
            Dictionary<string, Zone> callbackRow = new Dictionary<string, Zone>(StringComparer.Ordinal);
            for (int e = 0; e < entityList.Count; e++)
            {
                ModelEntity entity = entityList[e];
                Zone zone = entity.Present
                    ? TruthGeometry.ClassifyZone(entity.Coverage, observer.Visible, observer.Preload)
                    : Zone.NotFound;
                zoneRow[entity.Key] = zone;
                callbackRow[entity.Key] = entity.Present ? zone : Zone.Hidden;
            }

            zones[observerKeys[o]] = zoneRow;
            callbackZones[observerKeys[o]] = callbackRow;
        }

        return new ModelFrame
        {
            Index = index,
            Tick = tick,
            Kind = kind,
            TickStatus = tickStatus,
            VersionBefore = versionBefore,
            VersionAfter = version,
            Entities = states,
            Zones = zones,
            CallbackZones = callbackZones,
            Buckets = CaptureBuckets(),
            PoseOnlySampleCount = poseOnlyCount,
            ProcessedDueCount = processedDueCount,
            BoundaryPredictionCount = predictionCount,
            IssuedCertificateCount = issuedCount,
            RebuildCount = rebuildCount,
            ProviderKind = providerKind,
            FallbackThisFrame = fallbackThisFrame,
            EntityKeys = entityKeys,
            ObserverKeys = observerKeys
        };
    }

    private static ModelEntityState Snapshot(ModelEntity entity)
    {
        return new ModelEntityState
        {
            Key = entity.Key,
            Present = entity.Present,
            X = entity.X,
            Y = entity.Y,
            Z = entity.Z,
            Orientation = entity.Orientation,
            Shape = entity.Shape,
            PoseVersion = entity.PoseVersion,
            ShapeVersion = entity.ShapeVersion,
            HasPlan = entity.HasPlan,
            Plan = entity.Plan,
            Cells = entity.Present ? TruthGeometry.CellStrings(entity.G) : Array.Empty<string>(),
            Route = entity.Present ? entity.Route : "None",
            HasCertificate = entity.HasCert,
            IssuedTick = entity.HasCert ? entity.Issued : 0,
            ExpiresTick = entity.HasCert ? entity.Expires : 0,
            EffectiveHorizonTicks = entity.HasCert ? entity.Horizon : 0,
            CertificatePlanRevision = entity.HasCert ? entity.CertPlanRevision : 0,
            HasAppointment = entity.HasAppt,
            AppointmentDueTick = entity.HasAppt ? entity.ApptDue : 0,
            AppointmentMotionRevision = entity.HasAppt ? entity.ApptMotionRev : 0
        };
    }

    private Dictionary<GridCell, HashSet<string>> CaptureBuckets()
    {
        HashSet<GridCell> cells = new HashSet<GridCell>(probeCells);
        for (int index = 0; index < entityList.Count; index++)
        {
            ModelEntity entity = entityList[index];
            if (entity.Present)
            {
                cells.UnionWith(entity.G);
                cells.UnionWith(entity.Coverage);
            }
        }

        Dictionary<GridCell, HashSet<string>> buckets = new Dictionary<GridCell, HashSet<string>>();
        foreach (GridCell cell in cells)
        {
            HashSet<string> members = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < entityList.Count; index++)
            {
                ModelEntity entity = entityList[index];
                if (entity.Present && entity.Coverage.Contains(cell))
                {
                    members.Add(entity.Key);
                }
            }

            buckets[cell] = members;
        }

        return buckets;
    }
}
