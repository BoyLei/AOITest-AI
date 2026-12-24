using System;
using System.Collections.Generic;
namespace Independent.A21.Observer;

/// <summary>joint 固定 campaign 的独立模拟真值：三相机、Large 覆盖、批提交、死亡重生、静态卸载与回退。</summary>
internal static partial class OracleCampaign
{
    public static List<FrameData> JointCampaign(bool fish)
    {
        string providerKind = fish ? Oracle.FishProviderKind : Oracle.ReferenceProviderKind;
        string providerId = fish ? Oracle.FishProviderId : Oracle.ReferenceProviderId;
        int scenes = 2;
        int entities = (int)FixtureCountSum("scene-core", "scene-dup");
        Sim sim = new Sim();
        List<FrameData> frames = new();
        FrameData f0 = Start(sim, 0, 0, "joint-initial");
        Publish(sim, f0, sim.Version + 1, () =>
        {
            AddEntity(sim, "actor", Oracle.BoxCells(4, 4, 1, 1));
            AddEntity(sim, "large", Oracle.BoxCells(20, 4, 1, 1));
            AddEntity(sim, "rotator", Oracle.BoxCells(12, 4, 1, 1));
            AddEntity(sim, "guest", Oracle.BoxCells(12, 12, 1, 1));
            AddEntity(sim, "abort", Oracle.BoxCells(28, 4, 1, 1));
            AddEntity(sim, "large", Cells((-2, 0), (0, 0)));
        });
        Register(sim, "camA", Oracle.View(0, 0, 2, 0));
        Register(sim, "camB", Oracle.View(1, 0, 3, 0));
        Register(sim, "camC", Oracle.View(1, 1, 2, 1));
        Probe(f0, sim, "camA", "actor", true, "Coarse", sim.Version, true, new[] { "Coarse:0:0" }, true, "Visible", "FullInsideProof", false, false);
        Probe(f0, sim, "camC", "guest", true, "Coarse", sim.Version, true, new[] { "Coarse:1:1" }, true, "Visible", "FullInsideProof", false, false);
        Probe(f0, sim, "camA", "large", true, "Coarse", sim.Version, true, new[] { "Coarse:-2:0", "Coarse:0:0" }, true, "Visible", "FullInsideProof", false, false);
        Probe(f0, sim, "camB", "actor", true, "Coarse", sim.Version, false, new[] { "Coarse:0:0" }, true, "Visible", "ExactGeometry", false, true);
        Finish(sim, f0, providerKind, providerId, scenes, entities, 1);
        frames.Add(f0);
        string[] kinds = { "joint-initial", "sample", "sample", "sample", "sample", "large-move", "turn", "sample", "shape-change", "sample", "due-actor", "sample-after-due-abort", "replan-apply-aborted", "batch", "large-death-rebirth", "static-unload", "fallback-reference", "joint-final" };
        for (int i = 1; i <= 17; i++)
        {
            FrameData frame = Start(sim, i, i * 20, kinds[i]);
            if (i <= 16 && i != 5 && i != 12 && i != 13 && i != 14)
            {
                sim.Version++;
            }
            if (i == 5)
            {
                Publish(sim, frame, sim.Version + 1, () => AddEntity(sim, "large", Cells((1, 0), (3, 0))));
            }
            else if (i == 8)
            {
                Probe(frame, sim, "camB", "rotator", true, "Coarse", sim.Version, true, new[] { "Coarse:1:0" }, true, "Visible", "FullInsideProof", false, false);
                Probe(frame, sim, "camB", "rotator", true, "Coarse", sim.Version, false, new[] { "Coarse:1:0" }, true, "Visible", "ExactGeometry", false, true);
            }
            else if (i == 12)
            {
                Publish(sim, frame, sim.Version + 1, () => AddEntity(sim, "abort", Oracle.BoxCells(20, 4, 1, 1)));
            }
            else if (i == 13)
            {
                Dictionary<string, WorldSpatial.V1.Contracts.ViewSpec> update = new();
                update.Add("camA", Oracle.View(0, 0, 0, 1));
                Publish(sim, frame, sim.Version + 1, () => AddEntity(sim, "abort", Oracle.BoxCells(12, 12, 1, 1)), update);
            }
            else if (i == 14)
            {
                Publish(sim, frame, sim.Version + 1, () =>
                {
                    sim.Entities.Remove("large");
                    AddEntity(sim, "rebornLarge", Oracle.BoxCells(4, 4, 1, 1));
                });
                Probe(frame, sim, "camA", "rebornLarge", true, "Coarse", sim.Version, true, new[] { "Coarse:0:0" }, true, "Visible", "FullInsideProof", false, false);
                Probe(frame, sim, "camA", "large", false, "None", 0, false, Array.Empty<string>(), false, "None", "None", false, false);
            }
            else if (i == 17)
            {
                Probe(frame, sim, "camA", "actor", true, "Coarse", sim.Version, true, new[] { "Coarse:0:0" }, true, "Visible", "FullInsideProof", false, false);
            }
            int staticScenes = i >= 15 ? 1 : 2;
            int staticEntities = i >= 15 ? FixtureCount("scene-core") : (int)FixtureCountSum("scene-core", "scene-dup");
            long staticVersion = i >= 15 ? 2 : 1;
            string frameProviderKind = fish && i >= 16 ? Oracle.ReferenceProviderKind : providerKind;
            string frameProviderId = fish && i >= 16 ? Oracle.ReferenceProviderId : providerId;
            Finish(sim, frame, frameProviderKind, frameProviderId, staticScenes, staticEntities, staticVersion);
            frames.Add(frame);
        }
        return frames;
    }
}
