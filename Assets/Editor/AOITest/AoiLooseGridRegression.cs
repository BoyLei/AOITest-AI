using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 独立使用真实包围盒六面比较，验证增量松散网格的事件身份、查询与维护统计。
    /// </summary>
    public sealed class AoiLooseGridRegression
    {
        private const int Seed = 89137;
        private readonly IncrementalLooseGridCandidate candidate = new IncrementalLooseGridCandidate(8, 32, 1, 16, 8, 64, 32);
        private readonly Dictionary<int, Bounds> expected = new Dictionary<int, Bounds>();
        private readonly Dictionary<int, long> generations = new Dictionary<int, long>();
        private readonly List<int> actual = new List<int>();
        private readonly List<string> sections = new List<string>();
        private int assertions;
        private int queries;
        /// <summary>
        /// 执行全部独立回归。异常包含首处失败上下文，不返回伪造的通过报告。
        /// </summary>
        public static string Run()
        {
            var test = new AoiLooseGridRegression();
            test.TestDirtyAndIdentity();
            test.TestFatAndExactBounds();
            test.TestLayersAndFallback();
            test.TestRepeatedSkillResize();
            test.TestVerticalShrinkDoesNotDemote();
            test.TestEpochAndSwapBack();
            test.TestSeededTrace();
            test.TestSnapshotCompatibility();
            test.sections.Add("PASS assertions=" + test.assertions + ", queries=" + test.queries + ", seed=" + Seed);
            return string.Join("\n", test.sections);
        }

        private void Require(bool condition, string message)
        {
            assertions++;
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static Bounds Box(float x, float y, float z, float width, float height, float depth)
        {
            return new Bounds(new Vector3(x, y, z), new Vector3(width, height, depth));
        }

        private static bool Intersects(Bounds left, Bounds right)
        {
            Vector3 lo = left.min;
            Vector3 hi = left.max;
            Vector3 queryLo = right.min;
            Vector3 queryHi = right.max;
            return lo.x <= queryHi.x && hi.x >= queryLo.x && lo.y <= queryHi.y && hi.y >= queryLo.y && lo.z <= queryHi.z && hi.z >= queryLo.z;
        }

        private void Upsert(int slot, long generation, Bounds value, string context)
        {
            Require(candidate.QueueUpsert(slot, generation, value), context + ": upsert rejected");
            expected[slot] = value;
            generations[slot] = generation;
        }

        private void Remove(int slot, long generation, string context)
        {
            Require(candidate.QueueRemove(slot, generation), context + ": remove rejected");
            expected.Remove(slot);
            generations[slot] = generation;
        }

        private void RejectUpsert(int slot, long generation, Bounds value, string context)
        {
            int pending = candidate.PendingCount;
            long rejected = candidate.RejectedEvents;
            Require(!candidate.QueueUpsert(slot, generation, value), context + ": stale upsert accepted");
            Require(candidate.PendingCount == pending && candidate.RejectedEvents == rejected + 1, context + ": rejected event changed pending or count");
        }

        private void RejectRemove(int slot, long generation, string context)
        {
            int pending = candidate.PendingCount;
            long rejected = candidate.RejectedEvents;
            Require(!candidate.QueueRemove(slot, generation), context + ": stale remove accepted");
            Require(candidate.PendingCount == pending && candidate.RejectedEvents == rejected + 1, context + ": rejected remove changed pending or count");
        }

        private void Flush(string context, int dirty)
        {
            Require(candidate.PendingCount == dirty, context + ": pending slots before flush");
            candidate.FlushDirty();
            Require(candidate.PendingCount == 0, context + ": pending not cleared");
            Require(candidate.LastDirtyCount == dirty, context + ": dirty work count");
            Require(candidate.LastSnapshotScanned == 0, context + ": event path scanned snapshot");
            Require(candidate.ActiveCount == expected.Count, context + ": active count");
            Require(candidate.FineCount + candidate.CoarseCount + candidate.LargeCount == expected.Count, context + ": per-layer active count");
        }

        private void Query(Bounds volume, string context)
        {
            actual.Clear();
            actual.Add(int.MaxValue);
            candidate.Query(volume, actual);
            queries++;
            var seen = new HashSet<int>();
            foreach (int slot in actual)
            {
                Require(seen.Add(slot), context + ": duplicate candidate " + slot);
                Require(expected.TryGetValue(slot, out Bounds value) && Intersects(value, volume), context + ": wrong/stale candidate " + slot);
            }

            foreach (var pair in expected)
            {
                Require(seen.Contains(pair.Key) == Intersects(pair.Value, volume), context + ": candidate mismatch " + pair.Key);
            }
        }

        private void Empty(string context)
        {
            var slots = new List<int>(expected.Keys);
            foreach (int slot in slots)
            {
                Remove(slot, generations[slot], context);
            }

            Flush(context, slots.Count);
            Require(candidate.ActiveCount == 0 && candidate.FineCount == 0 && candidate.CoarseCount == 0 && candidate.LargeCount == 0, context + ": nonempty layer after deletion");
            Require(candidate.BucketCount == 0, context + ": empty grid retained active buckets");
            Query(Box(0, 0, 0, 20000, 20, 20000), context);
        }

        private void TestDirtyAndIdentity()
        {
            Bounds origin = Box(0, 0, 0, 1, 1, 1);
            Bounds far = Box(480, 0, -530, 1, 1, 1);
            Upsert(1, 1, origin, "identity");
            Flush("identity initial", 1);
            Query(origin, "initial query");
            Flush("stationary", 0);
            Require(candidate.LastReindexedCount == 0 && candidate.LastBucketAdds == 0 && candidate.LastBucketRemoves == 0, "stationary index changed");
            Upsert(1, 1, Box(100, 0, 100, 1, 1, 1), "merged intermediate");
            Upsert(1, 1, Box(-200, 0, 100, 1, 1, 1), "merged intermediate 2");
            Upsert(1, 1, far, "merged final teleport");
            Flush("teleport", 1);
            Require(candidate.LastReindexedCount == 1, "merged teleport reindexed more than one slot");
            Query(origin, "teleport old area");
            Query(far, "teleport final area");
            Query(Box(100, 0, 100, 2, 2, 2), "teleport intermediate never registered");
            Remove(1, 1, "despawn");
            RejectUpsert(1, 1, origin, "pending tombstone");
            Flush("despawn", 1);
            Query(far, "dead far removed");
            Require(candidate.GetLayer(1) == -1, "dead still belongs to layer");
            RejectUpsert(1, 1, origin, "committed tombstone");
            Upsert(1, 2, origin, "respawn");
            RejectRemove(1, 1, "stale death after respawn queued");
            RejectUpsert(1, 1, far, "stale move after respawn queued");
            Flush("respawn", 1);
            Query(origin, "new identity visible");
            Query(far, "old identity absent");
            Remove(1, 2, "same-batch death");
            Upsert(1, 3, far, "same-batch new generation");
            RejectRemove(1, 2, "old death after replacement");
            Flush("same-batch replacement", 1);
            Query(far, "replacement position");
            Query(origin, "replacement old position absent");
            Empty("identity cleanup");
            sections.Add("PASS dirty/coalescing/teleport/generation/tombstone");
        }

        private void TestFatAndExactBounds()
        {
            int slot = 10;
            // 8m格线左右摇摆。初始真实AABB宽.4，fat margin=1。
            Upsert(slot, 1, Box(7.95f, 0, 4, .4f, 1, .4f), "fat init");
            Flush("fat init", 1);
            Require(candidate.GetLayer(slot) == 0, "ordinary entity not in fine layer");
            for (int i = 0; i < 32; i++)
            {
                float x = i % 2 == 0 ? 8.1f : 7.9f;
                Upsert(slot, 1, Box(x, 0, 4, .4f, 1, .4f), "fat jitter " + i);
                Flush("fat jitter " + i, 1);
                Require(candidate.LastReindexedCount == 0 && candidate.LastBucketAdds == 0 && candidate.LastBucketRemoves == 0, "fat jitter reindexed at " + i);
                Query(Box(x, 0, 4, .1f, .1f, .1f), "current real box " + i);
                Query(Box(x + .7f, 0, 4, .1f, .1f, .1f), "fat only must not hit " + i);
                Query(Box(x, 3, 4, .1f, .1f, .1f), "height must not hit " + i);
            }

            // 当前包围盒移动至旧fat外，空间登记必须重算且旧区域精筛不命中。
            Bounds outside = Box(33.0f, 0, 4, .4f, 1, .4f);
            Upsert(slot, 1, outside, "fat escape");
            Flush("fat escape", 1);
            Require(candidate.LastReindexedCount == 1, "fat escape did not reindex exactly one entity");
            Require(candidate.LastBucketAdds > 0 && candidate.LastBucketRemoves > 0, "fat escape did not relocate membership");
            Query(outside, "fat escape new box");
            Query(Box(8, 0, 4, 1, 1, 1), "fat escape old box");
            Query(Box(33.25f, 0, 4, .1f, 1, .4f), "touch at x boundary");
            Empty("fat cleanup");
            sections.Add("PASS fat boundary jitter/true three-dimensional bounds/relocation");
        }

        private void TestLayersAndFallback()
        {
            Bounds cross = Box(8, 0, -8, 1, 1, 1);
            Bounds giant = Box(50, 0, -50, 60, 4, 60);
            Bounds huge = Box(-300, 0, 300, 1800, 5, 1800);
            Upsert(20, 1, cross, "cross two axes");
            Upsert(21, 1, giant, "boss");
            Upsert(22, 1, huge, "huge");
            Flush("layer init", 3);
            Require(candidate.GetLayer(20) == 0 && candidate.GetLayer(21) == 1 && candidate.GetLayer(22) == 2, "initial layer classification");
            Require(candidate.FineCount == 1 && candidate.CoarseCount == 1 && candidate.LargeCount == 1, "initial layer counts");
            Query(Box(8, 0, -8, 6, 1, 6), "cross-cell dedup negative coordinate");
            Query(Box(19, 0, -50, 4, 2, 4), "boss body in view while center outside");
            Query(Box(-950, 0, 950, 2, 1, 2), "huge fallback far from center");
            Query(Box(0, 0, 0, 6000, 20, 6000), "wide query fallback");
            Upsert(20, 1, Box(-100, 0, -100, 70, 1, 70), "fine to coarse");
            Flush("promote fine", 1);
            Require(candidate.GetLayer(20) == 1, "fine to coarse failed");
            Query(Box(-130, 0, -130, 5, 2, 5), "promoted query");
            Upsert(20, 1, Box(-100, 0, -100, 1, 1, 1), "shrink inside stored fat");
            Flush("shrink inside fat", 1);
            Require(candidate.GetLayer(20) == 0 && candidate.LastReindexedCount == 1, "shrink across demotion threshold did not repack");
            Query(Box(-130, 0, -130, 5, 2, 5), "shrunk body not old fat");
            Upsert(20, 1, Box(-100, 0, -100, 70, 1, 70), "fine to coarse again");
            Flush("promote fine again", 1);
            Require(candidate.GetLayer(20) == 1, "fine to coarse again failed");
            Upsert(20, 1, Box(-100, 0, -100, 1800, 2, 1800), "coarse to huge");
            Flush("promote coarse", 1);
            Require(candidate.GetLayer(20) == 2, "coarse to huge failed");
            Query(Box(-900, 0, -900, 2, 2, 2), "promoted huge body");
            // 移至旧fat外且缩小，确定触发升级/降级阈值而非只改真实Bounds。
            Upsert(20, 1, Box(2500, 0, 2500, 60, 4, 60), "huge to coarse");
            Flush("demote huge", 1);
            Require(candidate.GetLayer(20) == 1, "huge to coarse failed");
            Upsert(20, 1, Box(-2600, 0, -2600, 1, 1, 1), "coarse to fine");
            Flush("demote coarse", 1);
            Require(candidate.GetLayer(20) == 0, "coarse to fine failed");
            Query(Box(-2600, 0, -2600, 2, 2, 2), "demoted negative position");
            Query(Box(2500, 0, 2500, 100, 10, 100), "demotion old coarse region");
            Remove(22, 1, "delete fallback");
            Flush("delete fallback", 1);
            Require(candidate.GetLayer(22) == -1 && candidate.LargeCount == 0, "huge membership survives removal");
            Query(Box(-950, 0, 950, 2, 1, 2), "removed huge far region");
            Empty("layer cleanup");
            sections.Add("PASS cross-cell dedup/Boss/coarse/large/negative/upgrade/downgrade");
        }

        private void TestRepeatedSkillResize()
        {
            const int Slot = 40;
            const long Generation = 7;
            const float CenterX = 8;
            const float CenterZ = -8;
            long rejectedBefore = candidate.RejectedEvents;
            Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, 1, 1, 1), "skill original");
            Flush("skill original", 1);
            // 身份不变，格边附近反复受技能影响；扩大仍在初始fat内。
            for (int i = 0; i < 24; i++)
            {
                float size = i % 2 == 0 ? 2.5f : .5f;
                Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, size, size, size), "skill fine resize " + i);
                Flush("skill fine resize " + i, 1);
                Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 0 && candidate.LastReindexedCount == 0 && candidate.LastBucketAdds == 0 && candidate.LastBucketRemoves == 0, "skill fine resize changed identity/membership");
                Query(Box(CenterX + 1.1f, 0, CenterZ, .1f, .1f, .1f), "fine true edge toggles " + i);
                Query(Box(CenterX, 1.1f, CenterZ, .1f, .1f, .1f), "fine height edge toggles " + i);
            }

            // 同一个身份第一次大幅扩大，跨过细/粗分层阈值。
            Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, 60, 6, 60), "skill enlarge boss");
            Flush("skill enlarge boss", 1);
            Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 1 && candidate.LastReindexedCount == 1, "skill enlargement did not promote exactly one identity");
            for (int i = 0; i < 24; i++)
            {
                float size = i % 2 == 0 ? 14 : 18;
                Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, size, 1, size), "skill coarse oscillation " + i);
                Flush("skill coarse oscillation " + i, 1);
                Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 1 && candidate.LastReindexedCount == 0 && candidate.LastBucketAdds == 0 && candidate.LastBucketRemoves == 0, "fat-contained shrink/re-enlarge churned coarse layer");
                Query(Box(CenterX + 8, 0, CenterZ, .2f, 1, .2f), "boss threshold-band body hit toggles " + i);
            }

            // 大幅缩小，fresh fat 覆盖不超过8个细格，原地点就应降细层。
            Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, 1, 1, 1), "skill same-center coarse demotion");
            Flush("skill same-center coarse demotion", 1);
            Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 0 && candidate.LastReindexedCount == 1, "same-center coarse shrink did not demote");
            Query(Box(CenterX + 8, 0, CenterZ, .2f, 1, .2f), "demoted real body excludes former boss edge");
            for (int i = 0; i < 8; i++)
            {
                Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, 60, 6, 60), "skill re-enlarge " + i);
                Flush("skill re-enlarge " + i, 1);
                Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 1 && candidate.LastReindexedCount == 1, "repeated same-center expansion failed");
                Query(Box(CenterX + 20, 0, CenterZ, 1, 1, 1), "re-enlarged real body " + i);
                Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, 1, 1, 1), "skill shrink " + i);
                Flush("skill shrink " + i, 1);
                Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 0 && candidate.LastReindexedCount == 1, "repeated same-center shrink failed");
                Query(Box(CenterX + 20, 0, CenterZ, 1, 1, 1), "shrunk real body " + i);
            }

            Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, 1800, 6, 1800), "skill extreme enlarge");
            Flush("skill extreme enlarge", 1);
            Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 2 && candidate.LastReindexedCount == 1, "skill extreme enlarge did not promote exactly one identity");
            for (int i = 0; i < 24; i++)
            {
                float size = i % 2 == 0 ? 1600 : 1750;
                Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, size, 1, size), "skill large oscillation " + i);
                Flush("skill large oscillation " + i, 1);
                Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 2 && candidate.LastReindexedCount == 0 && candidate.LastBucketAdds == 0 && candidate.LastBucketRemoves == 0, "fat-contained shrink/re-enlarge churned fallback layer");
                Query(Box(CenterX - 840, 0, CenterZ, 1, 1, 1), "large real body edge toggles " + i);
            }

            // 超大对象同原点缩小满足新fresh fat粗层降阈，必须立即重打包。
            Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, 60, 4, 60), "skill same-center large demotion");
            Flush("skill same-center large demotion", 1);
            Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 1 && candidate.LastReindexedCount == 1, "same-center large shrink did not demote");
            Query(Box(CenterX - 840, 0, CenterZ, 1, 1, 1), "same-center demotion removes large body");
            Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, 1, 1, 1), "skill second coarse demotion");
            Flush("skill second coarse demotion", 1);
            Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 0 && candidate.LastReindexedCount == 1, "same-center second shrink failed");
            Upsert(Slot, Generation, Box(CenterX, 0, CenterZ, 1800, 6, 1800), "skill enlarge for teleport");
            Flush("skill enlarge for teleport", 1);
            Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 2 && candidate.LastReindexedCount == 1, "same-center re-enlarge for teleport failed");
            // 额外检查缩小并移出旧fat的迁移降级，不需要换身份。
            Upsert(Slot, Generation, Box(2000, 0, 2000, 60, 4, 60), "skill shrink and depart fat");
            Flush("skill shrink and depart fat", 1);
            Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 1 && candidate.LastReindexedCount == 1, "skill departure failed large-to-coarse demotion");
            Query(Box(2000, 0, 2000, 1, 1, 1), "coarse destination after shrink");
            Query(Box(CenterX - 700, 0, CenterZ, 1, 1, 1), "previous huge body must not hit");
            Upsert(Slot, Generation, Box(-2100, 0, -2100, 1, 1, 1), "skill shrink and depart coarse fat");
            Flush("skill shrink and depart coarse fat", 1);
            Require(candidate.ActiveCount == 1 && candidate.GetLayer(Slot) == 0 && candidate.LastReindexedCount == 1, "skill departure failed coarse-to-fine demotion");
            Query(Box(-2100, 0, -2100, 1, 1, 1), "fine destination after shrink");
            Query(Box(2000, 0, 2000, 1, 1, 1), "previous coarse body must not hit");
            Require(candidate.RejectedEvents == rejectedBefore, "valid same-generation resizing rejected");
            RejectRemove(Slot, Generation - 1, "old-generation remove after repeated resize");
            Remove(Slot, Generation, "original generation remains valid");
            Flush("skill final cleanup", 1);
            Require(candidate.ActiveCount == 0 && candidate.GetLayer(Slot) == -1 && candidate.BucketCount == 0, "skill removal left stale identity/registration");
            sections.Add("PASS same-identity skill resize: 72 within-layer oscillations, 8 repeated coarse/fine grow-shrink cycles, same-center large demotion, true XYZ");
        }

        private void TestVerticalShrinkDoesNotDemote()
        {
            const int Slot = 41;
            const long Generation = 3;
            Upsert(Slot, Generation, Box(6.5f, 0, 6.5f, 60, 8, 60), "vertical initial coarse");
            Flush("vertical initial coarse", 1);
            Require(candidate.GetLayer(Slot) == 1, "vertical fixture expected coarse");
            // fresh fat coverage at (6.5,6.5), size12+2 is 3x3=9: no fine demotion.
            Upsert(Slot, Generation, Box(6.5f, 0, 6.5f, 12, 8, 12), "vertical XZ threshold band");
            Flush("vertical XZ threshold band", 1);
            Require(candidate.GetLayer(Slot) == 1 && candidate.LastReindexedCount == 0, "XZ threshold band unexpectedly demoted");
            // Move the unchanged XZ size within old fat: fresh fat now covers 2x2=4.
            // The movement is not a shrink; old coarse bucket remains.
            Upsert(Slot, Generation, Box(8, 0, 8, 12, 8, 12), "vertical position shifts within fat");
            Flush("vertical position shifts within fat", 1);
            Require(candidate.GetLayer(Slot) == 1 && candidate.LastReindexedCount == 0, "position-only change unexpectedly demoted");
            // Pure Y shrink: XZ coverage could qualify but no XZ size reduction occurred.
            // Real 3D query must exclude former top without moving XZ memberships.
            Query(Box(8, 3, 8, .2f, .2f, .2f), "before vertical shrink");
            Upsert(Slot, Generation, Box(8, 0, 8, 12, 1, 12), "pure vertical shrink");
            Flush("pure vertical shrink", 1);
            Require(candidate.GetLayer(Slot) == 1 && candidate.LastReindexedCount == 0 && candidate.LastBucketAdds == 0 && candidate.LastBucketRemoves == 0, "pure Y shrank and churned XZ index");
            Query(Box(8, 3, 8, .2f, .2f, .2f), "after vertical shrink");
            Query(Box(8, 0, 8, .2f, .2f, .2f), "floor query after vertical shrink");
            // A genuine XZ shrink does cross the demotion threshold.
            Upsert(Slot, Generation, Box(8, 0, 8, 10, 1, 10), "actual XZ shrink");
            Flush("actual XZ shrink", 1);
            Require(candidate.GetLayer(Slot) == 0 && candidate.LastReindexedCount == 1, "actual XZ shrink failed demotion");
            Query(Box(8, 0, 8, .2f, .2f, .2f), "after actual XZ demotion");
            Empty("vertical cleanup");
            sections.Add("PASS pure Y shrink does not demote XZ layer; real 3D query updates");
        }

        private void TestEpochAndSwapBack()
        {
            var epoch = typeof(IncrementalLooseGridCandidate).GetField("epoch", BindingFlags.Instance | BindingFlags.NonPublic);
            Require(epoch != null, "Cannot force epoch rollover in test");
            Bounds body = Box(-8, 0, -8, 2, 2, 2);
            Upsert(30, 1, body, "stamp initial");
            Upsert(31, 1, body, "same buckets second entity");
            Flush("stamp init", 2);
            epoch.SetValue(candidate, 1);
            Query(body, "stamp both entries to epoch 2");
            Remove(30, 1, "swap back removal");
            Flush("swap back removal", 1);
            Query(body, "survivor must stay registered after swap back");
            Remove(31, 1, "remove swapped survivor");
            Flush("remove survivor", 1);
            Require(candidate.BucketCount == 0, "empty buckets after swap back removal");
            epoch.SetValue(candidate, int.MaxValue);
            Query(body, "empty index rollover to epoch 1");
            Upsert(30, 2, body, "resurrect prior stamp");
            Flush("resurrect prior stamp", 1);
            Query(body, "epoch 2 must return revived entry despite old stamp 2");
            Remove(32, 5, "death arrived before creation");
            RejectUpsert(32, 5, body, "same generation delayed birth");
            Flush("mortality fence", 1);
            RejectUpsert(32, 4, body, "prior generation delayed birth");
            Upsert(32, 6, body, "higher generation after tombstone");
            Flush("new generation after tombstone", 1);
            Query(body, "new generation and earlier revived entity");
            Empty("epoch cleanup");
            sections.Add("PASS forced epoch rollover/tombstone/swap-back");
        }

        private static Bounds RandomBox(System.Random random)
        {
            float size;
            int kind = random.Next(20);
            if (kind == 0)
            {
                size = 1400f;
            }
            else if (kind <= 3)
            {
                size = 60f;
            }
            else
            {
                size = (float)(.5 + random.NextDouble() * 3);
            }

            return Box(random.Next(-240, 241), random.Next(-5, 6), random.Next(-240, 241), size, 1 + random.Next(6), size);
        }

        private void TestSeededTrace()
        {
            var random = new System.Random(Seed);
            for (int i = 0; i < 600; i++)
            {
                int slot = 100 + random.Next(80);
                generations.TryGetValue(slot, out long generation);
                bool alive = expected.TryGetValue(slot, out Bounds oldValue);
                int action = random.Next(5);
                if (alive && action == 0)
                {
                    Remove(slot, generation, "trace death " + i);
                    RejectUpsert(slot, generation, RandomBox(random), "trace stale death " + i);
                }
                else
                {
                    long next = alive ? generation : generation + 1;
                    Upsert(slot, next, RandomBox(random), "trace upsert " + i);
                    if (action == 1)
                    {
                        Upsert(slot, next, RandomBox(random), "trace merge " + i);
                    }

                    if (next > 1)
                    {
                        RejectRemove(slot, next - 1, "trace stale remove " + i);
                    }
                }

                Flush("trace step " + i, 1);
                if (alive)
                {
                    Query(oldValue, "trace old region " + i);
                }

                if (expected.TryGetValue(slot, out Bounds newValue))
                {
                    Query(newValue, "trace new region " + i);
                }

                Query(RandomBox(random), "trace random region " + i);
                if (i % 20 == 0)
                {
                    Query(Box(0, 0, 0, 6400, 30, 6400), "trace broad pass " + i);
                }
            }

            Empty("trace cleanup");
            Flush("idle after all removal", 0);
            Require(candidate.LastReindexedCount == 0 && candidate.LastBucketAdds == 0 && candidate.LastBucketRemoves == 0, "empty idle changed index");
            sections.Add("PASS randomized 600 batches, fixed seed=" + Seed);
        }

        private void TestSnapshotCompatibility()
        {
            var bodies = new[]
            {
                Box(0, 0, 0, 1, 1, 1),
                Box(-8, 0, -8, 1, 1, 1),
                Box(30, 0, 30, 60, 2, 60)
            };
            var mask = new[]
            {
                true,
                false,
                true
            };
            candidate.Build(bodies, mask);
            expected[0] = bodies[0];
            expected[2] = bodies[2];
            Require(candidate.LastSnapshotScanned == bodies.Length, "Build must expose legacy snapshot work");
            Require(candidate.ActiveCount == 2, "Build active snapshot mismatch");
            Query(Box(0, 0, 0, 100, 10, 100), "snapshot build");
            var next = (Bounds[])bodies.Clone();
            next[0] = Box(400, 0, 400, 1, 1, 1);
            candidate.Update(next, new[] { true, true, false });
            expected[0] = next[0];
            expected[1] = next[1];
            expected.Remove(2);
            Require(candidate.LastSnapshotScanned == next.Length && candidate.LastDirtyCount == 3, "Legacy snapshot changes/scanned count");
            Query(Box(400, 0, 400, 10, 10, 10), "snapshot teleport");
            Query(Box(0, 0, 0, 100, 10, 100), "snapshot birth/death");
            candidate.Update(next, new[] { true, true, false });
            Require(candidate.LastSnapshotScanned == next.Length && candidate.LastDirtyCount == 0 && candidate.LastReindexedCount == 0, "Legacy stationary scan must not be reported as event no-scan");
            Query(Box(0, 0, 0, 1000, 20, 1000), "snapshot stationary");
            sections.Add("PASS legacy snapshot compatibility; O(N) discovery still recorded");
        }
    }
}
