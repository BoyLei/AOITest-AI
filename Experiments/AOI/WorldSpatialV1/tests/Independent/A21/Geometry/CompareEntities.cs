using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>独立比较器的实体快照与观察者区带比较。</summary>
internal static partial class CampaignCompare
{
    private static string CellKeyText(GridCell[] cells)
    {
        GridCell[] sorted = FigureRules.DistinctSorted(cells);
        List<string> parts = new List<string>();
        for (int i = 0; i < sorted.Length; i++)
        {
            parts.Add(FigureRules.CellKeyText(sorted[i]));
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Join(";", parts);
    }

    private static void CompareEntities(WorldFrameReadout actual, ExpectedFrame expected, string prefix, bool geometryCampaign)
    {
        Check.Equal(actual.Entities.Length, expected.Entities.Count, prefix + ".entities.count");
        foreach (KeyValuePair<string, ExpectedEntity> pair in expected.Entities)
        {
            string key = pair.Key;
            ExpectedEntity exp = pair.Value;
            Check.Ok(actual.TryGetEntity(key, out WorldEntityReadout ent), prefix + ".entity." + key + ".exists");
            string label = prefix + ".entity." + key;
            Check.Equal(ent.Present, exp.Present, label + ".present");
            if (!exp.Present)
            {
                Check.Equal(ent.Route, "None", label + ".route");
                Check.Equal(ent.RegisteredCells.Length, 0, label + ".cells");
                continue;
            }
            Check.Near(ent.X, exp.Position.X, label + ".x");
            Check.Near(ent.Y, exp.Position.Y, label + ".y");
            Check.Near(ent.Z, exp.Position.Z, label + ".z");
            Check.Near(ent.Orientation.X, exp.Orientation.X, label + ".qx");
            Check.Near(ent.Orientation.Y, exp.Orientation.Y, label + ".qy");
            Check.Near(ent.Orientation.Z, exp.Orientation.Z, label + ".qz");
            Check.Near(ent.Orientation.W, exp.Orientation.W, label + ".qw");
            Check.Equal(ent.Shape.Kind.ToString(), exp.Shape.Kind.ToString(), label + ".shapeKind");
            Check.Near(ent.Shape.Size.X, exp.Shape.Size.X, label + ".shapeSizeX");
            Check.Near(ent.Shape.Size.Y, exp.Shape.Size.Y, label + ".shapeSizeY");
            Check.Near(ent.Shape.Size.Z, exp.Shape.Size.Z, label + ".shapeSizeZ");
            Check.Near(ent.Shape.Radius, exp.Shape.Radius, label + ".shapeRadius");
            Check.Near(ent.Shape.Height, exp.Shape.Height, label + ".shapeHeight");
            Check.Equal(ent.PoseVersion, exp.PoseVersion, label + ".poseVersion");
            Check.Equal(ent.ShapeVersion, exp.ShapeVersion, label + ".shapeVersion");
            if (geometryCampaign)
            {
                Check.Near(ent.FatBounds.MinX, exp.FatBounds.MinX, label + ".fatMinX");
                Check.Near(ent.FatBounds.MinY, exp.FatBounds.MinY, label + ".fatMinY");
                Check.Near(ent.FatBounds.MinZ, exp.FatBounds.MinZ, label + ".fatMinZ");
                Check.Near(ent.FatBounds.MaxX, exp.FatBounds.MaxX, label + ".fatMaxX");
                Check.Near(ent.FatBounds.MaxY, exp.FatBounds.MaxY, label + ".fatMaxY");
                Check.Near(ent.FatBounds.MaxZ, exp.FatBounds.MaxZ, label + ".fatMaxZ");
                Check.Near(ent.TightBounds.MinX, exp.TightBounds.MinX, label + ".tightMinX");
                Check.Near(ent.TightBounds.MinY, exp.TightBounds.MinY, label + ".tightMinY");
                Check.Near(ent.TightBounds.MinZ, exp.TightBounds.MinZ, label + ".tightMinZ");
                Check.Near(ent.TightBounds.MaxX, exp.TightBounds.MaxX, label + ".tightMaxX");
                Check.Near(ent.TightBounds.MaxY, exp.TightBounds.MaxY, label + ".tightMaxY");
                Check.Near(ent.TightBounds.MaxZ, exp.TightBounds.MaxZ, label + ".tightMaxZ");
            }
            GridCell[] observedCells = FaultInjection.Cells(ent);
            Check.Equal(CellKeyText(observedCells), CellKeyText(exp.RegisteredCells), label + ".cells");
            Check.Equal(FaultInjection.Route(ent), exp.Route, label + ".route");
            if (geometryCampaign)
            {
                Check.Ok(!ent.HasPlan, label + ".noPlan");
                Check.Ok(!ent.HasAppointment, label + ".noAppointment");
                Check.Ok(!ent.HasCertificate, label + ".noCertificate");
            }
        }
    }

    private static void CompareObservers(WorldFrameReadout actual, ExpectedFrame expected, string prefix)
    {
        Check.Equal(actual.Observers.Length, expected.Observers.Count, prefix + ".observers.count");
        foreach (KeyValuePair<string, ExpectedObserver> pair in expected.Observers)
        {
            string key = pair.Key;
            ExpectedObserver exp = pair.Value;
            Check.Ok(actual.TryGetObserver(key, out WorldObserverReadout obs), prefix + ".observer." + key + ".exists");
            string label = prefix + ".observer." + key;
            Check.Equal(obs.Valid, exp.Valid, label + ".valid");
            Dictionary<string, string> zones = ReadoutParser.Zones(obs.Zones);
            Check.Equal(zones.Count, exp.Zones.Count, label + ".zones.count");
            foreach (KeyValuePair<string, string> zone in exp.Zones)
            {
                Check.Ok(zones.TryGetValue(zone.Key, out string zoneText), label + ".zones." + zone.Key + ".missing");
                Check.Equal(zoneText, zone.Value, label + ".zones." + zone.Key);
            }
            Dictionary<string, string> reduced = ReadoutParser.Zones(obs.ReducedZones);
            foreach (KeyValuePair<string, string> zone in exp.Zones)
            {
                string expectedReduced = zone.Value == "NotFound" ? "Failed" : zone.Value;
                Check.Ok(reduced.TryGetValue(zone.Key, out string reducedText), label + ".reducedZones." + zone.Key + ".missing");
                Check.Equal(reducedText, expectedReduced, label + ".reducedZones." + zone.Key);
            }
            Check.SetEqual(obs.Visible, exp.Visible, label + ".visible");
            Check.SetEqual(obs.Preload, exp.Preload, label + ".preload");
        }
    }
}
