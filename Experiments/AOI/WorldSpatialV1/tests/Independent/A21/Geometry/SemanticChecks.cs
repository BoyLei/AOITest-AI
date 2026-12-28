using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>面向 F01–F06 与 joint 几何跨域的显式语义断言（底层逐帧全字段由独立 oracle 比较覆盖）。</summary>
internal static partial class SemanticChecks
{
    private static WorldFrameReadout FrameAt(WorldFrameDriver driver, long tick)
    {
        for (int i = 0; i < driver.Frames.Count; i++)
        {
            if (driver.Frames[i].Tick == tick)
            {
                return driver.Frames[i];
            }
        }
        throw new InvalidOperationException("missing frame tick " + tick);
    }

    private static string Query(WorldFrameReadout frame, string cell)
    {
        string prefix = cell + "=>";
        for (int i = 0; i < frame.StaticState.Queries.Length; i++)
        {
            if (frame.StaticState.Queries[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                return frame.StaticState.Queries[i].Substring(prefix.Length);
            }
        }
        throw new InvalidOperationException("missing static query " + cell);
    }

    private static string Identity(WorldFrameReadout frame, string prefix)
    {
        string start = prefix + "=>";
        for (int i = 0; i < frame.StaticState.Identities.Length; i++)
        {
            if (frame.StaticState.Identities[i].StartsWith(start, StringComparison.Ordinal))
            {
                return frame.StaticState.Identities[i].Substring(start.Length);
            }
        }
        throw new InvalidOperationException("missing identity " + prefix);
    }

    private static bool HasMember(WorldFrameReadout frame, string cell, string entityKey)
    {
        for (int i = 0; i < frame.Buckets.Length; i++)
        {
            WorldBucketReadout bucket = frame.Buckets[i];
            if (bucket.Cell != cell)
            {
                continue;
            }
            for (int m = 0; m < bucket.Members.Length; m++)
            {
                if (bucket.Members[m] == entityKey)
                {
                    return true;
                }
            }
            return false;
        }
        return false;
    }

    private static HashSet<string> PublishedMembership(WorldFrameReadout frame)
    {
        var pairs = new HashSet<string>(StringComparer.Ordinal);
        foreach (WorldBucketReadout bucket in frame.Buckets)
        {
            foreach (string member in bucket.Members)
            {
                pairs.Add(bucket.Cell + "/" + member);
            }
        }
        return pairs;
    }

    private static bool HasCallback(WorldFrameReadout frame, string observer, long version, string entity, string oldZone, string newZone)
    {
        for (int i = 0; i < frame.Callbacks.Length; i++)
        {
            WorldCallbackRecord record = frame.Callbacks[i];
            if (record.ObserverKey != observer || record.Version != version)
            {
                continue;
            }
            for (int c = 0; c < record.Changes.Length; c++)
            {
                WorldZoneChangeReadout change = record.Changes[c];
                if (change.Entity == entity && change.OldZone == oldZone && change.NewZone == newZone)
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static void Geometry(WorldFrameDriver driver)
    {
        WorldFrameReadout f0 = FrameAt(driver, 0);
        Check.Equal(Query(f0, "0,0"), "s1:l1:e1", "geom.F01.bigCubeCell00");
        Check.Equal(Query(f0, "2,2"), "s1:l1:e1", "geom.F01.bigCubeCell22");
        Check.Equal(Query(f0, "0,1"), "s1:l1:e1,s1:l2:e1", "geom.F01.bigAndSphereOverlap");
        Check.Ok(Identity(f0, "1:1").Contains("cells=0,0;0,1;0,2;1,0;1,1;1,2;2,0;2,1;2,2|large=0|verts=8|tris=36", StringComparison.Ordinal), "geom.F01.bigCubeIdentity");
        Check.Equal(Query(f0, "1,1"), "s1:l1:e1,s1:l2:e1", "geom.F02.sphereCenterCross");
        Check.Equal(Query(f0, "2,2"), "s1:l1:e1", "geom.F02.sphereCornerExcluded");
        Check.Ok(Identity(f0, "1:2").Contains("cells=0,1;1,0;1,1;1,2;2,1|large=0|verts=0|tris=0", StringComparison.Ordinal), "geom.F02.sphereFiveCells");
        Check.Equal(Query(f0, "4,1"), "", "geom.F03.lHoleEmptyNoBboxFill");
        Check.Ok(Identity(f0, "1:3").Contains("cells=3,0;3,1;4,0|large=0|verts=16|tris=72", StringComparison.Ordinal), "geom.F03.lThreeCellsAndMesh");
        Check.Equal(Query(f0, "5,1"), "s2:l1:e2", "geom.F03.crossSceneLocalOne");
        Check.Equal(Query(f0, "7,5"), "s2:l10:e2", "geom.F03.crossSceneLocalTen");
        Check.Equal(Query(f0, "1,5"), "s3:l1:e3", "geom.F03.thirdSceneSeparateEpoch");
        Check.Ok(Identity(f0, "2:1").StartsWith("s2:l1:e2|", StringComparison.Ordinal), "geom.F03.sameLocalDifferentPackageIdentity");
        Check.Equal(f0.StaticState.Scenes, 3, "geom.F03.threeStaticScenes");
        Check.Equal(f0.StaticState.Entities, 7, "geom.F03.staticEntityCount");
        Check.Equal(f0.Operations[0].VersionAfter, 0, "geom.E01.staticImportNoDynamicVersion");
        Check.Ok(!AnyStaticMember(f0), "geom.E01.staticNeverInDynamicBuckets");
        Check.Equal(f0.Entities.Length, 7, "geom.E01.dynamicSeparateFromStatic");

        WorldEntityReadout neg = Entity(f0, "neg");
        Check.Equal(string.Join(";", neg.RegisteredCells), "Coarse:-1:-1;Coarse:-2:-1", "geom.F04.negativeClosedCells");
        Check.Equal(neg.Route, "Coarse", "geom.F04.negativeCoarseRoute");
        Check.Equal(Entity(f0, "big").Route, "Large", "geom.F04.bigLargeRoute");
        Check.Equal(Entity(f0, "fine").Route, "Fine", "geom.F04.fineFineRoute");
        Check.Ok(HasMember(f0, "Coarse:2:0", "big") && HasMember(f0, "Coarse:2:0", "lbox") && HasMember(f0, "Coarse:2:0", "multi"), "geom.F04.sameCellMultipleEntities");
        Check.Ok(HasMember(f0, "Coarse:0:0", "big") && HasMember(f0, "Coarse:0:0", "fine"), "geom.F04.staticDynamicCoexistCell00");

        WorldFrameReadout f100 = FrameAt(driver, 100);
        Check.Equal(Entity(f100, "multi").Route, "Coarse", "geom.F04.multiCoarseMigration");
        Check.Ok(HasMember(f100, "Coarse:0,1".Replace(",", ":"), "multi") && HasMember(f100, "Coarse:1:0", "multi"), "geom.F04.multiExplicitFourCells");
        Check.Ok(HasMember(f100, "Coarse:-2:0", "big") && HasMember(f100, "Coarse:0:0", "big") && !HasMember(f100, "Coarse:1:0", "big"), "geom.F04.bigExplicitWestOnly");
        Check.Ok(HasCallback(f100, "west", 2, "big", "Hidden", "Visible"), "geom.F04.westLargeNet");
        Check.Ok(HasCallback(f100, "east", 2, "lbox", "Visible", "Hidden"), "geom.F04.eastLboxNet");
        Check.Equal(FrameAt(driver, 150).Callbacks.Length, 0, "geom.F04.stableFrameNoCallback");

        WorldFrameReadout f200 = FrameAt(driver, 200);
        Check.Ok(HasCallback(f200, "west", 3, "big", "Visible", "Hidden") && HasCallback(f200, "east", 3, "big", "Hidden", "Visible"), "geom.F04.largeMoveDualObserverNet");
        Check.Ok(HasMember(f200, "Coarse:1:0", "big") && HasMember(f200, "Coarse:3:0", "big") && !HasMember(f200, "Coarse:0:0", "big"), "geom.F04.largeMoveBuckets");

        WorldFrameReadout f300 = FrameAt(driver, 300);
        Check.Equal(f300.VersionBefore, 3, "geom.F06.batchVersionBefore");
        Check.Equal(f300.VersionAfter, 4, "geom.F06.batchVersionAfter");
        Check.Equal(f300.Operations[2].MembershipChanges, 0, "geom.F06.preTickMembershipChanges");
        var memberDelta = PublishedMembership(f200);
        memberDelta.SymmetricExceptWith(PublishedMembership(f300));
        Check.SetEqual(memberDelta, new[] { "Coarse:1:0/big", "Coarse:3:0/big", "Coarse:-2:0/big", "Coarse:0:0/big" },
            "geom.F06.fourNetMembershipChangesAtTick");
        Check.Equal(f300.Callbacks.Length, 1, "geom.F06.batchOnlyNetObserver");
        Check.Ok(HasCallback(f300, "west", 4, "big", "Hidden", "Visible"), "geom.F06.batchWestHiddenToVisible");
        Check.Ok(HasMember(f300, "Coarse:-2:0", "big") && HasMember(f300, "Coarse:0:0", "big"), "geom.F06.batchFinalCoverage");

        WorldFrameReadout f340 = FrameAt(driver, 340);
        Check.Equal(f340.VersionBefore, 4, "geom.F06.roundtripVersionBefore");
        Check.Equal(f340.VersionAfter, 4, "geom.F06.roundtripZeroVersion");
        Check.Equal(f340.Operations[2].MembershipChanges, 0, "geom.F06.roundtripZeroChanges");
        Check.Equal(f340.Callbacks.Length, 0, "geom.F06.roundtripNoNotice");
        Check.Ok(!HasMember(f340, "Coarse:10:0", "multi") && HasMember(f340, "Coarse:0:0", "multi"), "geom.F06.roundtripFinalCoverage");

        WorldFrameReadout f400 = FrameAt(driver, 400);
        Check.Equal(f400.VersionAfter, 4, "geom.F06.abortNoVersion");
        Check.Ok(Entity(f400, "kid").Present && HasMember(f400, "Coarse:4:2", "kid"), "geom.F06.abortNoLeak");
        Check.Equal(f400.Callbacks.Length, 0, "geom.F06.abortNoNotice");

        WorldFrameReadout f450 = FrameAt(driver, 450);
        Check.Ok(!Entity(f450, "kid").Present && !HasMember(f450, "Coarse:4:2", "kid"), "geom.F05.oldRemoved");
        Check.Equal(f450.Operations[1].Status, "InvalidHandle", "geom.F05.oldHandleCoverageRejected");
        Check.Equal(f450.Operations[1].Route, "None", "geom.F05.oldHandleRouteNone");
        Check.Ok(Entity(f450, "reborn").Present && Entity(f450, "reborn").Route == "Fine" && HasMember(f450, "Coarse:0:0", "reborn"), "geom.F05.rebirthFineOnZeroZero");
        Check.Ok(f450.TryGetObserver("west", out WorldObserverReadout west450) && ReadoutParser.Zones(west450.Zones)["kid"] == "NotFound", "geom.F05.oldHandleObserverNotFound");

        WorldFrameReadout f500 = FrameAt(driver, 500);
        Check.Equal(f500.StaticState.Scenes, 2, "geom.F03.unloadRemovesScene");
        Check.Equal(f500.StaticState.Entities, 5, "geom.F03.unloadLeavesFive");
        Check.Equal(f500.StaticState.Version, 2, "geom.F03.unloadStaticVersion");
        Check.Equal(Query(f500, "5,1"), "", "geom.F03.unloadedSceneQueryEmpty");
        Check.Equal(Query(f500, "7,5"), "", "geom.F03.unloadedSceneSecondCellEmpty");
        Check.Equal(Identity(f500, "2:1"), "absent", "geom.F03.unloadedIdentityAbsent");
        Check.Ok(Identity(f500, "1:1").StartsWith("s1:l1:e1|", StringComparison.Ordinal) && Identity(f500, "3:1").StartsWith("s3:l1:e3|", StringComparison.Ordinal), "geom.F03.unloadDoesNotDisturbOthers");
        Check.Equal(f500.Precision.Length, 0, "geom.F03.unloadNoDynamicVersionEffect");
        Check.Equal(f500.VersionAfter, 6, "geom.F03.unloadPublishesOnce");

        Check.Equal(f0.Precision.Length, 5, "geom.A16.fiveFrame0Probes");
        Check.Equal(f0.Precision[0].Decision, "FullInsideProof", "geom.A16.fullInsideNoBody");
        Check.Equal(f0.Precision[0].Layer, "Coarse", "geom.A16.layerLabelCoarse");
        Check.Equal(f0.Precision[1].Decision, "FullOutsideProof", "geom.A16.fullOutsideNoBody");
        Check.Equal(f0.Precision[2].Decision, "ExactGeometry", "geom.A16.finiteHeightBoundaryExact");
        Check.Equal(f0.Precision[3].Decision, "ExactGeometry", "geom.A16.incompleteFallbackExact");
        Check.Equal(f0.Precision[4].Decision, "FullInsideProof", "geom.A16.bigLargeCoverageInside");
        Check.Equal(f100.Precision.Length, 2, "geom.A16.frame100Probes");
        Check.SetEqual(f100.Precision[0].CoverageCells, new[] { "Coarse:0:0", "Coarse:-2:0" }, "geom.A16.explicitCoverageNotRepresentative");
    }

    /// <summary>旧退役切换场景在同一 Fish 内连续推进，旧预约和证书不能被无故重签或提前处理。</summary>
    public static void SameFishContinuity(WorldFrameDriver driver)
    {
        WorldFrameReadout before = FrameAt(driver, 300);
        WorldFrameReadout current = FrameAt(driver, 320);
        WorldFrameReadout final = FrameAt(driver, 340);
        WorldEntityReadout first = Entity(before, "actor");
        WorldEntityReadout middle = Entity(current, "actor");
        WorldEntityReadout last = Entity(final, "actor");
        Check.Equal(current.Kind, "same-fish-continuity", "joint.continuity.kind");
        Check.Equal(current.Operations.Length, 1, "joint.continuity.operationCount");
        Check.Equal(current.Operations[0].Kind, "SetPosition", "joint.continuity.operation");
        Check.Ok(first.Present && middle.Present && last.Present, "joint.continuity.actorPresent");
        Check.Near(first.X, 4.34, "joint.continuity.position300");
        Check.Near(middle.X, 4.38, "joint.continuity.position320");
        Check.Near(last.X, 4.38, "joint.continuity.position340");
        Check.Ok(first.HasPlan && middle.HasPlan && last.HasPlan, "joint.continuity.plan");
        Check.Ok(first.HasCertificate && middle.HasCertificate && last.HasCertificate, "joint.continuity.certificate");
        Check.Ok(first.HasAppointment && middle.HasAppointment && last.HasAppointment, "joint.continuity.appointment");
        Check.Equal(first.AppointmentMotionRevision, 2, "joint.continuity.revision300");
        Check.Equal(middle.AppointmentMotionRevision, 2, "joint.continuity.revision320");
        Check.Equal(last.AppointmentMotionRevision, 2, "joint.continuity.revision340");
        Check.Equal(first.AppointmentDueTick, 440, "joint.continuity.due300");
        Check.Equal(middle.AppointmentDueTick, 440, "joint.continuity.due320");
        Check.Equal(last.AppointmentDueTick, 440, "joint.continuity.due340");
        Check.Equal(middle.AppointmentRevision, first.AppointmentRevision, "joint.continuity.oldAppointment320");
        Check.Equal(last.AppointmentRevision, first.AppointmentRevision, "joint.continuity.oldAppointment340");
        Check.Ok(middle.Certificate == first.Certificate && last.Certificate == first.Certificate, "joint.continuity.oldCertificate");
        Check.Equal(current.Diagnostics.ProcessedDueCount, before.Diagnostics.ProcessedDueCount, "joint.continuity.noExtraDue320");
        Check.Equal(final.Diagnostics.ProcessedDueCount, before.Diagnostics.ProcessedDueCount, "joint.continuity.noExtraDue340");
        Check.Equal(current.Diagnostics.IssuedCertificateCount, before.Diagnostics.IssuedCertificateCount, "joint.continuity.noReissue320");
        Check.Equal(final.Diagnostics.IssuedCertificateCount, before.Diagnostics.IssuedCertificateCount, "joint.continuity.noReissue340");
        Check.Equal(current.Diagnostics.RejectedDue, before.Diagnostics.RejectedDue, "joint.continuity.noReject320");
        Check.Equal(final.Diagnostics.RejectedDue, before.Diagnostics.RejectedDue, "joint.continuity.noReject340");
        foreach (WorldFrameReadout frame in driver.Frames)
        {
            Check.Equal(frame.Diagnostics.ProviderKind, "FishMMO", "joint.continuity.provider." + frame.Tick);
            Check.Equal(frame.Diagnostics.ProviderId, "fishmmo-timerwheel-1155a0dee2f9", "joint.continuity.providerId." + frame.Tick);
        }
    }

    private static WorldEntityReadout Entity(WorldFrameReadout frame, string key)
    {
        if (!frame.TryGetEntity(key, out WorldEntityReadout entity))
        {
            throw new InvalidOperationException("missing entity " + key);
        }
        return entity;
    }

    private static bool AnyStaticMember(WorldFrameReadout frame)
    {
        for (int i = 0; i < frame.Buckets.Length; i++)
        {
            WorldBucketReadout bucket = frame.Buckets[i];
            for (int m = 0; m < bucket.Members.Length; m++)
            {
                if (bucket.Members[m].StartsWith("s1:", StringComparison.Ordinal) || bucket.Members[m].StartsWith("s2:", StringComparison.Ordinal) || bucket.Members[m].StartsWith("s3:", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }
}
