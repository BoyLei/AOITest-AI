using System;
using System.Collections.Generic;
namespace Independent.A21.Observer;

/// <summary>observer 固定 campaign 的独立模拟真值。</summary>
internal static partial class OracleCampaign
{
    public static List<FrameData> ObserverCampaign(bool fish)
    {
        string providerKind = fish ? Oracle.FishProviderKind : Oracle.ReferenceProviderKind;
        string providerId = fish ? Oracle.FishProviderId : Oracle.ReferenceProviderId;
        int scenes = 2;
        int entities = (int)FixtureCountSum("scene-core", "scene-dup");
        Sim sim = new Sim();
        List<FrameData> frames = new();
        FrameData f0 = Start(sim, 0, 0, "observer-baseline");
        Publish(sim, f0, sim.Version + 1, () =>
        {
            AddEntity(sim, "e1", Oracle.BoxCells(4, 4, 1, 1));
            AddEntity(sim, "e2", Oracle.BoxCells(12, 4, 1, 1));
            AddEntity(sim, "e3", Oracle.BoxCells(4, 12, 1, 1));
            AddEntity(sim, "e4", Oracle.BoxCells(12, 12, 1, 1));
        });
        Register(sim, "obsA", Oracle.View(0, 0, 0, 1));
        Register(sim, "obsB", Oracle.View(1, 0, 1, 1));
        Register(sim, "obsC", Oracle.View(1, 1, 2, 1));
        Probe(f0, sim, "obsA", "e1", true, "Coarse", sim.Version, true, new[] { "Coarse:0:0" }, true, "Visible", "FullInsideProof", false, false);
        Probe(f0, sim, "obsB", "e2", true, "Coarse", sim.Version, true, new[] { "Coarse:1:0" }, true, "Visible", "FullInsideProof", false, false);
        Probe(f0, sim, "obsA", "e1", true, "Coarse", sim.Version, false, new[] { "Coarse:0:0" }, true, "Visible", "ExactGeometry", false, true);
        Probe(f0, sim, "obsA", "e4", true, "Coarse", sim.Version, true, new[] { "Coarse:1:1" }, true, "Visible", "FullInsideProof", false, false);
        Finish(sim, f0, providerKind, providerId, scenes, entities, 1);
        frames.Add(f0);
        FrameData f1 = Start(sim, 1, 100, "observer-jump-a");
        Dictionary<string, WorldSpatial.V1.Contracts.ViewSpec> u1 = new();
        u1.Add("obsA", Oracle.View(0, 1, 1, 1));
        Publish(sim, f1, sim.Version + 1, NoOp, u1);
        Finish(sim, f1, providerKind, providerId, scenes, entities, 1);
        frames.Add(f1);
        FrameData f2 = Start(sim, 2, 200, "observer-batch");
        Dictionary<string, WorldSpatial.V1.Contracts.ViewSpec> u2 = new();
        u2.Add("obsB", Oracle.View(0, 0, 0, 1));
        Publish(sim, f2, sim.Version + 1, () => AddEntity(sim, "e1", Oracle.BoxCells(12, 4, 1, 1)), u2);
        Finish(sim, f2, providerKind, providerId, scenes, entities, 1);
        frames.Add(f2);
        FrameData f3 = Start(sim, 3, 300, "observer-static-dynamic");
        Publish(sim, f3, sim.Version + 1, () => AddEntity(sim, "guest", Oracle.BoxCells(12, 12, 1, 1)));
        Probe(f3, sim, "obsC", "e4", true, "Coarse", sim.Version, true, new[] { "Coarse:1:1" }, true, "Visible", "FullInsideProof", false, false);
        Probe(f3, sim, "obsC", "guest", true, "Coarse", sim.Version, true, new[] { "Coarse:1:1" }, true, "Visible", "FullInsideProof", false, false);
        Finish(sim, f3, providerKind, providerId, scenes, entities, 1);
        frames.Add(f3);
        FrameData f4 = Start(sim, 4, 400, "observer-death-rebirth");
        Publish(sim, f4, sim.Version + 1, () =>
        {
            sim.Entities.Remove("e2");
            AddEntity(sim, "reborn", Oracle.BoxCells(4, 12, 1, 1));
        });
        Finish(sim, f4, providerKind, providerId, scenes, entities, 1);
        frames.Add(f4);
        FrameData f5 = Start(sim, 5, 500, "observer-far-jump");
        Dictionary<string, WorldSpatial.V1.Contracts.ViewSpec> u5 = new();
        u5.Add("obsA", Oracle.View(6, 6, 6, 7));
        Publish(sim, f5, sim.Version + 1, NoOp, u5);
        Finish(sim, f5, providerKind, providerId, scenes, entities, 1);
        frames.Add(f5);
        FrameData f6 = Start(sim, 6, 600, "observer-remove");
        sim.Observers["obsB"].Alive = false;
        sim.LastZones.Remove("obsB");
        sim.Version++;
        Finish(sim, f6, providerKind, providerId, scenes, entities, 1);
        frames.Add(f6);
        return frames;
    }
}
