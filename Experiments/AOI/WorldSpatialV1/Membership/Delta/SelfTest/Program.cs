using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Ports;

/// <summary>作者的 A06 集合差量与正式成员索引正反自测；不替代独立测试。</summary>
internal static class Program
{
    private static readonly CellKey sentinel = new((IndexLayer)99, int.MinValue, int.MinValue);
    private static readonly EntityHandle sentinelHandle = new(new WorldSession(-1, -1), -1, -1);
    private static int checks;

    private static void Main()
    {
        try
        {
            CheckPureDiffCases();
            CheckPureRejections();
            CheckIndexDeltaAndCounters();
            CheckRoundTrip();
            CheckReverseRead();
            CheckWrongGeneration();
            CheckLayersAndUnsubscribed();
            CheckAtomicRejectAndRebuild();
            CheckClearAndEmpty();
            CheckNegativeControl();
            Console.WriteLine("PASS checks=" + checks);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL " + error.Message);
            Console.Error.WriteLine(error.StackTrace);
            Environment.ExitCode = 1;
        }
    }

    private static CellKey F(int x, int z)
    {
        return new CellKey(IndexLayer.Fine, x, z);
    }

    private static CellKey K(IndexLayer layer, int x, int z)
    {
        return new CellKey(layer, x, z);
    }

    private static CellKey[] Square(int originX, int originZ)
    {
        var cells = new CellKey[9];
        int index = 0;
        for (int x = 0; x < 3; x++)
        {
            for (int z = 0; z < 3; z++)
            {
                cells[index] = F(originX + x, originZ + z);
                index++;
            }
        }
        return cells;
    }

    private static void Expect(bool value, string label)
    {
        if (!value)
        {
            throw new InvalidOperationException(label);
        }
        checks++;
    }

    private static string Describe<T>(IEnumerable<T> values)
    {
        return "{" + string.Join(",", values.Select(value => value!.ToString()!).OrderBy(text => text, StringComparer.Ordinal)) + "}";
    }

    private static bool SameSet<T>(IEnumerable<T> left, IEnumerable<T> right)
    {
        return new HashSet<T>(left).SetEquals(right);
    }

    private static (HashSet<CellKey> Added, HashSet<CellKey> Removed) OracleDiff(
        IEnumerable<CellKey> registered,
        IEnumerable<CellKey> target)
    {
        var oldSet = new HashSet<CellKey>(registered);
        var newSet = new HashSet<CellKey>(target);
        var added = new HashSet<CellKey>(newSet);
        added.ExceptWith(oldSet);
        var removed = new HashSet<CellKey>(oldSet);
        removed.ExceptWith(newSet);
        return (added, removed);
    }

    private static void CheckPureDiff(string label, CellKey[] registered, CellKey[] target)
    {
        var registeredSet = new HashSet<CellKey>(registered);
        var targetSet = new HashSet<CellKey>(target);
        var (expectedAdded, expectedRemoved) = OracleDiff(registered, target);
        int expectedShared = registeredSet.Count(cell => targetSet.Contains(cell));
        int capacity = registered.Length + target.Length + 2;
        var addedBuffer = new CellKey[capacity];
        var removedBuffer = new CellKey[capacity];
        Array.Fill(addedBuffer, sentinel);
        Array.Fill(removedBuffer, sentinel);
        CellDeltaResult result = CellDeltaRules.Diff(registered, target, addedBuffer, removedBuffer);
        Expect(result.Status == CellDeltaStatus.Computed, label + " computed");
        Expect(result.AddedWritten == expectedAdded.Count && result.RemovedWritten == expectedRemoved.Count, label + " counts");
        Expect(result.AddedRequired == result.AddedWritten && result.RemovedRequired == result.RemovedWritten, label + " required");
        Expect(result.SharedCount == expectedShared, label + " shared");
        CellKey[] actualAdded = addedBuffer.AsSpan(0, result.AddedWritten).ToArray();
        CellKey[] actualRemoved = removedBuffer.AsSpan(0, result.RemovedWritten).ToArray();
        Expect(SameSet(actualAdded, expectedAdded), label + " added expected=" + Describe(expectedAdded) + " actual=" + Describe(actualAdded));
        Expect(SameSet(actualRemoved, expectedRemoved), label + " removed expected=" + Describe(expectedRemoved) + " actual=" + Describe(actualRemoved));
        Expect(actualAdded.All(cell => !registeredSet.Contains(cell)), label + " added is new only");
        Expect(actualRemoved.All(cell => !targetSet.Contains(cell)), label + " removed absent from target");
        Expect(!actualAdded.Any(actualRemoved.Contains), label + " added removed disjoint");
        Expect(addedBuffer.Skip(result.AddedWritten).All(cell => cell == sentinel), label + " added tail untouched");
        Expect(removedBuffer.Skip(result.RemovedWritten).All(cell => cell == sentinel), label + " removed tail untouched");
    }

    private static void CheckPureDiffCases()
    {
        CheckPureDiff("negatives", [F(-3, -7), F(-1, 2), F(0, 0)], [F(-3, -7), F(1, -2), F(-1, 2)]);
        CheckPureDiff("negative crossing zero", [F(-1, -1), F(0, 0)], [F(-2, -2), F(-1, -1), F(1, 1)]);
        CheckPureDiff("same count different keys", [F(0, 0), F(1, 0), F(2, 0)], [F(9, 9), F(8, 8), F(7, 7)]);
        CheckPureDiff("partial overlap", [F(0, 0), F(1, 0), F(2, 0), F(1, 1)], [F(1, 0), F(2, 0), F(3, 0), F(1, 1), F(0, 1)]);
        CheckPureDiff("complete overlap", [F(-2, -2), F(0, 0), F(2, 2)], [F(2, 2), F(-2, -2), F(0, 0)]);
        CheckPureDiff("complete disjoint", [F(0, 0), F(0, 1)], [F(5, 5), F(5, 6), F(5, 7)]);
        CheckPureDiff("multi cell squares", Square(0, 0), Square(1, 1));
        CheckPureDiff("multi cell negatives", [F(-2, -2), F(-1, -2), F(0, -2), F(-2, -1), F(-1, -1)], [F(-1, -2), F(0, -2), F(0, -1), F(1, -1)]);
        CheckPureDiff("layers distinct", [K(IndexLayer.Fine, 0, 0), K(IndexLayer.Coarse, 0, 0)], [K(IndexLayer.Coarse, 0, 0), K(IndexLayer.Large, 0, 0)]);
        CheckPureDiff("empty to populated", [], [F(-1, 0), F(0, 0)]);
        CheckPureDiff("populated to empty", [F(-1, 0), F(0, 0)], []);
        CheckPureDiff("empty both", [], []);
        CellKey[] oldPair = [F(-2, -1), F(0, 0), K(IndexLayer.Coarse, 3, 4)];
        CellKey[] newPair = [F(0, 0), F(2, 3), K(IndexLayer.Coarse, 3, 4), K(IndexLayer.Large, -1, -1)];
        CheckPureDiff("round trip forward", oldPair, newPair);
        CheckPureDiff("round trip backward", newPair, oldPair);
        var forward = RunDiff(oldPair, newPair);
        var backward = RunDiff(newPair, oldPair);
        Expect(forward.Added.SetEquals(backward.Removed) && forward.Removed.SetEquals(backward.Added), "pure round trip swaps added removed");
        Expect(forward.Added.All(cell => !oldPair.Contains(cell)) && forward.Removed.All(cell => !newPair.Contains(cell)), "pure round trip no intersection writes");
    }

    private static (HashSet<CellKey> Added, HashSet<CellKey> Removed) RunDiff(CellKey[] registered, CellKey[] target)
    {
        int capacity = registered.Length + target.Length + 1;
        var added = new CellKey[capacity];
        var removed = new CellKey[capacity];
        CellDeltaResult result = CellDeltaRules.Diff(registered, target, added, removed);
        if (result.Status != CellDeltaStatus.Computed)
        {
            throw new InvalidOperationException("diff did not compute: " + result.Status);
        }
        return (
            new HashSet<CellKey>(added.AsSpan(0, result.AddedWritten).ToArray()),
            new HashSet<CellKey>(removed.AsSpan(0, result.RemovedWritten).ToArray()));
    }

    private static void CheckPureRejections()
    {
        CellKey[] registered = [F(0, 0), F(1, 0), F(2, 0)];
        CellKey[] target = [F(1, 0), F(3, 0), F(4, 0)];
        var shortAdded = new CellKey[] { sentinel };
        var largeRemoved = new CellKey[5];
        Array.Fill(largeRemoved, sentinel);
        CellDeltaResult result = CellDeltaRules.Diff(registered, target, shortAdded, largeRemoved);
        Expect(result.Status == CellDeltaStatus.InsufficientCapacity, "added capacity reject");
        Expect(result.AddedWritten == 0 && result.RemovedWritten == 0 && result.AddedRequired == 2 && result.RemovedRequired == 2 && result.SharedCount == 1, "added capacity details");
        Expect(shortAdded.All(cell => cell == sentinel) && largeRemoved.All(cell => cell == sentinel), "added capacity atomic untouched");
        var largeAdded = new CellKey[5];
        Array.Fill(largeAdded, sentinel);
        var shortRemoved = new CellKey[] { sentinel };
        result = CellDeltaRules.Diff(registered, target, largeAdded, shortRemoved);
        Expect(result.Status == CellDeltaStatus.InsufficientCapacity && result.AddedWritten == 0 && result.RemovedWritten == 0 && result.AddedRequired == 2 && result.RemovedRequired == 2, "removed capacity reject");
        Expect(largeAdded.All(cell => cell == sentinel) && shortRemoved.All(cell => cell == sentinel), "removed capacity atomic untouched");
        var addedBuffer = new CellKey[4];
        var removedBuffer = new CellKey[4];
        Array.Fill(addedBuffer, sentinel);
        Array.Fill(removedBuffer, sentinel);
        CellKey[] duplicateRegistered = [F(0, 0), F(0, 0)];
        result = CellDeltaRules.Diff(duplicateRegistered, target, addedBuffer, removedBuffer);
        Expect(result.Status == CellDeltaStatus.InvalidInput && result.AddedWritten == 0 && result.RemovedWritten == 0, "duplicate registered rejected");
        Expect(addedBuffer.All(cell => cell == sentinel) && removedBuffer.All(cell => cell == sentinel), "duplicate registered atomic untouched");
        CellKey[] duplicateTarget = [F(1, 0), F(1, 0)];
        result = CellDeltaRules.Diff(registered, duplicateTarget, addedBuffer, removedBuffer);
        Expect(result.Status == CellDeltaStatus.InvalidInput && result.AddedWritten == 0 && result.RemovedWritten == 0, "duplicate target rejected");
        Expect(addedBuffer.All(cell => cell == sentinel) && removedBuffer.All(cell => cell == sentinel), "duplicate target atomic untouched");
        CellKey[] badTarget = [F(1, 0), new CellKey((IndexLayer)5, 0, 0)];
        result = CellDeltaRules.Diff(registered, badTarget, addedBuffer, removedBuffer);
        Expect(result.Status == CellDeltaStatus.InvalidInput && result.AddedWritten == 0 && result.RemovedWritten == 0, "invalid layer target rejected");
        Expect(addedBuffer.All(cell => cell == sentinel) && removedBuffer.All(cell => cell == sentinel), "invalid layer target atomic untouched");
        CellKey[] badRegistered = [new CellKey((IndexLayer)(-1), 0, 0)];
        result = CellDeltaRules.Diff(badRegistered, target, addedBuffer, removedBuffer);
        Expect(result.Status == CellDeltaStatus.InvalidInput, "negative enum layer rejected");
        Expect(addedBuffer.All(cell => cell == sentinel) && removedBuffer.All(cell => cell == sentinel), "invalid layer registered atomic untouched");
    }

    private static void ExpectEntities(IEnumerable<EntityHandle> actual, IEnumerable<EntityHandle> expected, string label)
    {
        Expect(SameSet(actual, expected), label + " expected=" + Describe(expected) + " actual=" + Describe(actual));
    }

    private static void ExpectCellMembers(CellMembershipIndex index, CellKey cell, EntityHandle[] expected, string label)
    {
        var buffer = new EntityHandle[Math.Max(expected.Length + 3, 1)];
        Array.Fill(buffer, sentinelHandle);
        CellReadResult result = index.ReadCell(cell, buffer);
        Expect(result.Status == CellReadStatus.Complete, label + " complete");
        Expect(result.Required == expected.Length && result.Written == expected.Length, label + " counts");
        Expect(result.Version == index.Version, label + " version");
        ExpectEntities(buffer.AsSpan(0, result.Written).ToArray(), expected, label + " members");
        Expect(buffer.Skip(result.Written).All(handle => handle == sentinelHandle), label + " tail untouched");
    }

    private static Dictionary<CellKey, HashSet<EntityHandle>> Capture(CellMembershipIndex index, CellKey[] universe)
    {
        var snapshot = new Dictionary<CellKey, HashSet<EntityHandle>>();
        foreach (CellKey cell in universe)
        {
            var buffer = new EntityHandle[128];
            CellReadResult result = index.ReadCell(cell, buffer);
            if (result.Status != CellReadStatus.Complete)
            {
                throw new InvalidOperationException("snapshot buffer insufficient at " + cell);
            }
            snapshot.Add(cell, new HashSet<EntityHandle>(buffer.AsSpan(0, result.Written).ToArray()));
        }
        return snapshot;
    }

    private static void ExpectSnapshotEqual(
        Dictionary<CellKey, HashSet<EntityHandle>> actual,
        Dictionary<CellKey, HashSet<EntityHandle>> expected,
        string label)
    {
        Expect(actual.Count == expected.Count, label + " cell count");
        foreach (KeyValuePair<CellKey, HashSet<EntityHandle>> pair in expected)
        {
            Expect(actual.TryGetValue(pair.Key, out HashSet<EntityHandle>? members) && members.SetEquals(pair.Value),
                label + " at " + pair.Key);
        }
    }

    private static void CheckIndexDeltaAndCounters()
    {
        var world = new WorldSession(101, 202);
        var index = new CellMembershipIndex(world);
        Expect(index.Owner == world && index.Version == 0 && index.BucketAdds == 0 && index.BucketRemoves == 0 &&
            index.BucketCount == 0 && index.EntityCount == 0 && index.BucketVisits == 0, "empty index");
        var a = new EntityHandle(world, 0, 1);
        var b = new EntityHandle(world, 3, 4);
        CellKey[] oldA = [F(-1, -1), F(0, 0), F(1, 0), F(0, 1), K(IndexLayer.Coarse, 0, 0)];
        CellKey[] newA = [F(0, 0), F(1, 0), F(2, 0), F(0, 1), K(IndexLayer.Coarse, 0, 0), K(IndexLayer.Large, -5, -6)];
        CellKey[] cellsB = [F(0, 0), F(7, -4), K(IndexLayer.Large, -5, -6)];
        MembershipUpdate first = index.SetMembership(a, oldA);
        Expect(first.Status == MembershipChangeStatus.Applied && first.Version == 1 && first.AddedCount == oldA.Length && first.RemovedCount == 0, "initial A update");
        Expect(index.BucketAdds == oldA.Length && index.BucketRemoves == 0 && index.Version == 1 && index.EntityCount == 1 && index.BucketCount == oldA.Length, "initial A counters");
        MembershipUpdate second = index.SetMembership(b, cellsB);
        Expect(second.Status == MembershipChangeStatus.Applied && second.Version == 2 && second.AddedCount == cellsB.Length && second.RemovedCount == 0, "initial B update");
        ExpectCellMembers(index, F(0, 0), [a, b], "shared initial cell");
        ExpectCellMembers(index, F(7, -4), [b], "B negative cell");
        ExpectCellMembers(index, F(-1, -1), [a], "A negative cell");
        var (expectedAdded, expectedRemoved) = OracleDiff(oldA, newA);
        long adds = index.BucketAdds;
        long removes = index.BucketRemoves;
        long version = index.Version;
        int naiveWrites = oldA.Length + newA.Length;
        MembershipUpdate changed = index.SetMembership(a, newA);
        Expect(changed.Status == MembershipChangeStatus.Applied && changed.Version == version + 1, "partial update version");
        Expect(changed.AddedCount == expectedAdded.Count && changed.RemovedCount == expectedRemoved.Count, "partial update counts");
        Expect(index.BucketAdds - adds == expectedAdded.Count && index.BucketRemoves - removes == expectedRemoved.Count, "bucket counters equal diff sizes");
        Expect(expectedAdded.Count + expectedRemoved.Count < naiveWrites, "partial diff does not clear and rebuild");
        foreach (CellKey cell in oldA.Concat(newA).Concat(cellsB).Distinct())
        {
            var expected = new List<EntityHandle>();
            if (newA.Contains(cell))
            {
                expected.Add(a);
            }
            if (cellsB.Contains(cell))
            {
                expected.Add(b);
            }
            ExpectCellMembers(index, cell, expected.ToArray(), "after partial update " + cell);
        }
        CellKey[] swapped = [F(10, 10), F(11, 11), F(12, 12), F(13, 13), F(14, 14), F(15, 15)];
        var (swapAdded, swapRemoved) = OracleDiff(newA, swapped);
        Expect(swapAdded.Count == 6 && swapRemoved.Count == 6, "same count different keys oracle");
        adds = index.BucketAdds;
        removes = index.BucketRemoves;
        version = index.Version;
        MembershipUpdate swapUpdate = index.SetMembership(a, swapped);
        Expect(swapUpdate.Status == MembershipChangeStatus.Applied && swapUpdate.Version == version + 1, "same count swap version");
        Expect(swapUpdate.AddedCount == swapAdded.Count && swapUpdate.RemovedCount == swapRemoved.Count, "same count swap counts");
        Expect(index.BucketAdds - adds == swapAdded.Count && index.BucketRemoves - removes == swapRemoved.Count, "same count swap counters");
        ExpectCellMembers(index, F(-1, -1), [], "old negative cell cleared after swap");
        ExpectCellMembers(index, F(10, 10), [a], "new swap cell present");
        ExpectCellMembers(index, F(0, 0), [b], "B kept in shared cell after A swap");
        adds = index.BucketAdds;
        removes = index.BucketRemoves;
        version = index.Version;
        MembershipUpdate identical = index.SetMembership(a, swapped);
        Expect(identical.Status == MembershipChangeStatus.Unchanged && identical.Version == version && identical.AddedCount == 0 && identical.RemovedCount == 0, "identical unchanged");
        Expect(index.BucketAdds == adds && index.BucketRemoves == removes && index.Version == version, "identical no bucket writes");
        ExpectCellMembers(index, F(10, 10), [a], "identical keeps membership");
        MembershipUpdate emptyTarget = index.SetMembership(a, []);
        Expect(emptyTarget.Status == MembershipChangeStatus.Applied && emptyTarget.AddedCount == 0 && emptyTarget.RemovedCount == swapped.Length && emptyTarget.Version == version + 1, "empty target removes all A");
        Expect(index.BucketRemoves - removes == swapped.Length && index.BucketAdds == adds, "empty target counters");
        Expect(index.EntityCount == 1 && index.BucketCount == cellsB.Length, "entity and bucket counts after empty target");
        ExpectCellMembers(index, F(0, 0), [b], "B remains after A empty target");
    }

    private static void CheckRoundTrip()
    {
        var world = new WorldSession(303, 404);
        var index = new CellMembershipIndex(world);
        var handle = new EntityHandle(world, 2, 9);
        CellKey[] oldCells = [F(-2, -1), F(0, 0), K(IndexLayer.Coarse, 3, 4), K(IndexLayer.Large, -1, -1)];
        CellKey[] midCells = [F(0, 0), F(2, 3), K(IndexLayer.Coarse, 3, 4), K(IndexLayer.Static, 7, 7)];
        CellKey[] universe = oldCells.Concat(midCells).Distinct().ToArray();
        MembershipUpdate initial = index.SetMembership(handle, oldCells);
        Expect(initial.Status == MembershipChangeStatus.Applied && initial.Version == 1, "round trip initial");
        var baseline = Capture(index, universe);
        var (added1, removed1) = OracleDiff(oldCells, midCells);
        MembershipUpdate forward = index.SetMembership(handle, midCells);
        Expect(forward.Status == MembershipChangeStatus.Applied && forward.AddedCount == added1.Count && forward.RemovedCount == removed1.Count && forward.Version == 2, "round trip forward update");
        Expect(index.BucketAdds == oldCells.Length + added1.Count && index.BucketRemoves == removed1.Count, "round trip forward counters");
        var (added2, removed2) = OracleDiff(midCells, oldCells);
        Expect(added2.SetEquals(removed1) && removed2.SetEquals(added1), "round trip oracle swaps");
        MembershipUpdate backward = index.SetMembership(handle, oldCells);
        Expect(backward.Status == MembershipChangeStatus.Applied && backward.AddedCount == added2.Count && backward.RemovedCount == removed2.Count && backward.Version == 3, "round trip backward update");
        Expect(index.BucketAdds == oldCells.Length + added1.Count + added2.Count && index.BucketRemoves == removed1.Count + removed2.Count, "round trip cumulative counters");
        Expect(index.EntityCount == 1 && index.BucketCount == oldCells.Length, "round trip counts");
        ExpectSnapshotEqual(Capture(index, universe), baseline, "round trip restores membership");
        var forwardSummary = RunDiff(oldCells, midCells);
        var backwardSummary = RunDiff(midCells, oldCells);
        Expect(forwardSummary.Added.SetEquals(backwardSummary.Removed) && forwardSummary.Removed.SetEquals(backwardSummary.Added), "pure and index round trip agree");
    }

    private static void CheckReverseRead()
    {
        var world = new WorldSession(505, 606);
        var index = new CellMembershipIndex(world);
        CellKey sharedCell = F(200, -200);
        var shared = new[]
        {
            new EntityHandle(world, 0, 1),
            new EntityHandle(world, 1, 1),
            new EntityHandle(world, 2, 1)
        };
        for (int i = 0; i < shared.Length; i++)
        {
            MembershipUpdate update = index.SetMembership(shared[i], [sharedCell, F(100 + i, -100)]);
            Expect(update.Status == MembershipChangeStatus.Applied && update.AddedCount == 2, "reverse shared setup " + i);
        }
        var uniqueHandles = new List<EntityHandle>();
        var uniqueCells = new List<CellKey>();
        for (int i = 0; i < 300; i++)
        {
            var handle = new EntityHandle(world, i + 10, 1);
            CellKey cell = new((IndexLayer)(i % 4), (i % 17) - 8, (i / 17) - 5);
            MembershipUpdate update = index.SetMembership(handle, [cell]);
            Expect(update.Status == MembershipChangeStatus.Applied && update.AddedCount == 1, "reverse populate " + i);
            uniqueHandles.Add(handle);
            uniqueCells.Add(cell);
        }
        Expect(index.BucketCount > 300 && index.EntityCount == 303, "large sparse index built");
        long visits = index.BucketVisits;
        var probe = new EntityHandle[2];
        Array.Fill(probe, sentinelHandle);
        CellReadResult read = index.ReadCell(uniqueCells[123], probe);
        Expect(read.Status == CellReadStatus.Complete && read.Required == 1 && read.Written == 1 && probe[0] == uniqueHandles[123], "single cell exact read");
        Expect(probe[1] == sentinelHandle, "single cell tail untouched");
        Expect(index.BucketVisits == visits + 1, "single cell read one bucket visit");
        visits = index.BucketVisits;
        CellReadResult emptyRead = index.ReadCell(F(-999, 999), Span<EntityHandle>.Empty);
        Expect(emptyRead.Status == CellReadStatus.Complete && emptyRead.Required == 0 && emptyRead.Written == 0 && emptyRead.Version == index.Version, "empty cell complete");
        Expect(index.BucketVisits == visits + 1, "empty cell one bucket visit");
        visits = index.BucketVisits;
        var small = new[] { sentinelHandle, sentinelHandle };
        CellReadResult insufficient = index.ReadCell(sharedCell, small);
        Expect(insufficient.Status == CellReadStatus.InsufficientCapacity && insufficient.Required == 3 && insufficient.Written == 0 && insufficient.Version == index.Version, "reverse insufficient capacity rejected");
        Expect(index.BucketVisits == visits + 1, "insufficient capacity one bucket visit");
        Expect(small.All(handle => handle == sentinelHandle), "reverse insufficient capacity leaves buffer untouched");
        var exact = new EntityHandle[3];
        CellReadResult exactRead = index.ReadCell(sharedCell, exact);
        Expect(exactRead.Status == CellReadStatus.Complete && exactRead.Required == 3 && exactRead.Written == 3, "reverse exact capacity complete");
        ExpectEntities(exact, shared, "shared reverse exact members");
        ExpectCellMembers(index, sharedCell, shared, "shared reverse with larger buffer");
        visits = index.BucketVisits;
        var untouched = new[] { sentinelHandle };
        CellReadResult invalid = index.ReadCell(new CellKey((IndexLayer)7, 0, 0), untouched);
        Expect(invalid.Status == CellReadStatus.InvalidCell && invalid.Required == 0 && invalid.Written == 0 && untouched[0] == sentinelHandle, "invalid cell rejected without read");
        Expect(index.BucketVisits == visits, "invalid cell no bucket visit");
        ExpectCellMembers(index, F(100, -100), [shared[0]], "shared entity own cell");
        ExpectCellMembers(index, F(101, -100), [shared[1]], "second shared entity own cell");
    }

    private static void CheckWrongGeneration()
    {
        var world = new WorldSession(707, 808);
        var index = new CellMembershipIndex(world);
        var h1 = new EntityHandle(world, 4, 1);
        Expect(index.SetMembership(h1, [F(0, 0), F(1, 1)]).Status == MembershipChangeStatus.Applied, "gen1 setup");
        long version = index.Version;
        long adds = index.BucketAdds;
        long removes = index.BucketRemoves;
        var h2Early = new EntityHandle(world, 4, 2);
        MembershipUpdate conflict = index.SetMembership(h2Early, [F(2, 2)]);
        Expect(conflict.Status == MembershipChangeStatus.Conflict && conflict.Version == version, "new generation while old active conflicts");
        Expect(index.Version == version && index.BucketAdds == adds && index.BucketRemoves == removes, "conflict no state change");
        ExpectCellMembers(index, F(0, 0), [h1], "old generation preserved on conflict");
        ExpectCellMembers(index, F(2, 2), [], "conflict target not written");
        MembershipUpdate cleared = index.ClearMembership(h1);
        Expect(cleared.Status == MembershipChangeStatus.Applied && cleared.RemovedCount == 2 && cleared.Version == version + 1, "gen1 cleared");
        ExpectCellMembers(index, F(0, 0), [], "gen1 cell cleared");
        var h2 = new EntityHandle(world, 4, 2);
        MembershipUpdate accepted = index.SetMembership(h2, [F(2, 2)]);
        Expect(accepted.Status == MembershipChangeStatus.Applied && accepted.AddedCount == 1, "gen2 accepted after clear");
        version = index.Version;
        adds = index.BucketAdds;
        removes = index.BucketRemoves;
        MembershipUpdate stale = index.SetMembership(h1, [F(3, 3)]);
        Expect(stale.Status == MembershipChangeStatus.StaleGeneration && stale.Version == version && stale.AddedCount == 0 && stale.RemovedCount == 0, "stale generation write rejected");
        MembershipUpdate staleClear = index.ClearMembership(h1);
        Expect(staleClear.Status == MembershipChangeStatus.StaleGeneration && staleClear.Version == version, "stale generation clear rejected");
        Expect(index.Version == version && index.BucketAdds == adds && index.BucketRemoves == removes, "stale rejected no counters");
        ExpectCellMembers(index, F(3, 3), [], "stale target not written");
        ExpectCellMembers(index, F(2, 2), [h2], "new generation intact after stale");
        MembershipUpdate grow = index.SetMembership(h2, [F(2, 2), F(4, 4)]);
        Expect(grow.Status == MembershipChangeStatus.Applied && grow.AddedCount == 1 && grow.RemovedCount == 0, "new generation update");
        ExpectCellMembers(index, F(4, 4), [h2], "new generation expanded");
        MembershipUpdate wrongWorld = index.SetMembership(h2 with { Owner = new WorldSession(9, 9) }, [F(5, 5)]);
        Expect(wrongWorld.Status == MembershipChangeStatus.InvalidHandle, "wrong world owner rejected");
        MembershipUpdate wrongSession = index.SetMembership(h2 with { Owner = new WorldSession(707, 809) }, [F(5, 5)]);
        Expect(wrongSession.Status == MembershipChangeStatus.InvalidHandle, "wrong session owner rejected");
        MembershipUpdate zeroGeneration = index.SetMembership(new EntityHandle(world, 4, 0), [F(5, 5)]);
        Expect(zeroGeneration.Status == MembershipChangeStatus.InvalidHandle, "zero generation rejected");
        MembershipUpdate negativeSlot = index.SetMembership(new EntityHandle(world, -1, 2), [F(5, 5)]);
        Expect(negativeSlot.Status == MembershipChangeStatus.InvalidHandle, "negative slot rejected");
        MembershipUpdate invalidClear = index.ClearMembership(new EntityHandle(world, -1, 2));
        Expect(invalidClear.Status == MembershipChangeStatus.InvalidHandle, "invalid handle clear rejected");
        Expect(index.Version == version + 1 && index.BucketAdds == adds + 1 && index.BucketRemoves == removes, "only accepted update changed counters");
        ExpectCellMembers(index, F(5, 5), [], "invalid handles never wrote");
        MembershipUpdate clearH2 = index.ClearMembership(h2);
        Expect(clearH2.Status == MembershipChangeStatus.Applied && clearH2.RemovedCount == 2, "clear gen2");
        MembershipUpdate staleAfterClear = index.SetMembership(h1, [F(6, 6)]);
        Expect(staleAfterClear.Status == MembershipChangeStatus.StaleGeneration, "stale remains rejected after newer cleared");
        var h3 = new EntityHandle(world, 4, 3);
        MembershipUpdate nextGeneration = index.SetMembership(h3, [F(7, 7)]);
        Expect(nextGeneration.Status == MembershipChangeStatus.Applied && nextGeneration.AddedCount == 1, "higher generation allowed after clear");
        ExpectCellMembers(index, F(7, 7), [h3], "higher generation registered");
    }

    private static bool IsSubscribed(ViewRect region, CellKey cell)
    {
        return cell.X >= region.MinX && cell.X <= region.MaxX && cell.Z >= region.MinZ && cell.Z <= region.MaxZ;
    }

    private static void CheckLayersAndUnsubscribed()
    {
        var world = new WorldSession(909, 1010);
        var index = new CellMembershipIndex(world);
        var a = new EntityHandle(world, 0, 1);
        var b = new EntityHandle(world, 1, 1);
        CellKey fine = K(IndexLayer.Fine, 2, -3);
        CellKey coarse = K(IndexLayer.Coarse, 2, -3);
        CellKey large = K(IndexLayer.Large, 2, -3);
        CellKey staticCell = K(IndexLayer.Static, 2, -3);
        CellKey[] allLayers = [fine, coarse, large, staticCell];
        MembershipUpdate layerUpdate = index.SetMembership(a, allLayers);
        Expect(layerUpdate.Status == MembershipChangeStatus.Applied && layerUpdate.AddedCount == 4, "same xz across four layers distinct");
        foreach (CellKey cell in allLayers)
        {
            ExpectCellMembers(index, cell, [a], "layer isolated " + cell.Layer);
        }
        Expect(index.SetMembership(b, [coarse]).Status == MembershipChangeStatus.Applied, "add b to coarse layer");
        ExpectCellMembers(index, fine, [a], "fine layer unchanged");
        ExpectCellMembers(index, coarse, [a, b], "coarse layer shared");
        ExpectCellMembers(index, large, [a], "large layer unchanged");
        ExpectCellMembers(index, staticCell, [a], "static layer unchanged");
        CellKey newStatic = K(IndexLayer.Static, 9, -9);
        CellKey newLarge = K(IndexLayer.Large, -9, 7);
        CellKey[] movedLayers = [fine, coarse, newStatic, newLarge];
        var (layerAdded, layerRemoved) = OracleDiff(allLayers, movedLayers);
        long adds = index.BucketAdds;
        long removes = index.BucketRemoves;
        MembershipUpdate layerMove = index.SetMembership(a, movedLayers);
        Expect(layerMove.Status == MembershipChangeStatus.Applied && layerMove.AddedCount == layerAdded.Count && layerMove.RemovedCount == layerRemoved.Count, "layer move counts");
        Expect(index.BucketAdds - adds == layerAdded.Count && index.BucketRemoves - removes == layerRemoved.Count, "layer move counters");
        ExpectCellMembers(index, staticCell, [], "old static layer removed");
        ExpectCellMembers(index, large, [], "old large layer removed");
        ExpectCellMembers(index, newStatic, [a], "new static layer added");
        ExpectCellMembers(index, newLarge, [a], "new large layer added");
        ExpectCellMembers(index, fine, [a], "fine layer retained");
        ExpectCellMembers(index, coarse, [a, b], "coarse layer retained with b");
        var subscribed = new ViewRect(-8, -8, 8, 8);
        CellKey nearCell = F(0, 0);
        CellKey farCell = F(4000, -4000);
        Expect(IsSubscribed(subscribed, nearCell) && !IsSubscribed(subscribed, farCell), "subscription region classification");
        var nearEntity = new EntityHandle(world, 5, 2);
        var farEntity = new EntityHandle(world, 6, 2);
        CellKey nearSecond = F(1, 0);
        CellKey farSecond = F(4001, -4001);
        long addsBefore = index.BucketAdds;
        long removesBefore = index.BucketRemoves;
        Expect(index.SetMembership(nearEntity, [nearCell, nearSecond]).Status == MembershipChangeStatus.Applied, "subscribed region add");
        Expect(index.SetMembership(farEntity, [farCell]).Status == MembershipChangeStatus.Applied, "unsubscribed region add");
        ExpectCellMembers(index, nearCell, [nearEntity], "subscribed cell maintained");
        ExpectCellMembers(index, farCell, [farEntity], "unsubscribed cell maintained");
        addsBefore = index.BucketAdds;
        removesBefore = index.BucketRemoves;
        MembershipUpdate nearMove = index.SetMembership(nearEntity, [nearSecond, F(2, 0)]);
        MembershipUpdate farMove = index.SetMembership(farEntity, [farSecond]);
        Expect(nearMove.Status == MembershipChangeStatus.Applied && farMove.Status == MembershipChangeStatus.Applied, "both regions transition applied");
        Expect(nearMove.AddedCount == farMove.AddedCount && nearMove.RemovedCount == farMove.RemovedCount, "unsubscribed transition equals subscribed");
        Expect(index.BucketAdds - addsBefore == 2 && index.BucketRemoves - removesBefore == 2, "unsubscribed diff counters");
        ExpectCellMembers(index, farCell, [], "unsubscribed old cell removed");
        ExpectCellMembers(index, farSecond, [farEntity], "unsubscribed new cell present");
        Expect(!IsSubscribed(subscribed, farSecond), "far second still outside subscription");
    }

    private static void CheckAtomicRejectAndRebuild()
    {
        var world = new WorldSession(111, 222);
        var index = new CellMembershipIndex(world);
        var e0 = new EntityHandle(world, 0, 1);
        var e1 = new EntityHandle(world, 1, 1);
        CellKey[] cells0 = [F(-1, -1), F(0, 0), F(1, 1)];
        CellKey[] cells1 = [F(0, 0), K(IndexLayer.Coarse, 4, 5)];
        Expect(index.SetMembership(e0, cells0).Status == MembershipChangeStatus.Applied, "atomic setup e0");
        Expect(index.SetMembership(e1, cells1).Status == MembershipChangeStatus.Applied, "atomic setup e1");
        CellKey[] accepted = [F(2, 2), K(IndexLayer.Static, -3, 4)];
        CellKey[] universe = cells0.Concat(cells1).Concat(accepted).Distinct().ToArray();
        var before = Capture(index, universe);
        long version = index.Version;
        long adds = index.BucketAdds;
        long removes = index.BucketRemoves;
        CellKey[] duplicateTarget = [F(2, 2), F(2, 2)];
        MembershipUpdate duplicate = index.SetMembership(e0, duplicateTarget);
        Expect(duplicate.Status == MembershipChangeStatus.InvalidInput && duplicate.Version == version, "duplicate target rejected atomically");
        Expect(index.Version == version && index.BucketAdds == adds && index.BucketRemoves == removes, "duplicate reject no counters");
        ExpectSnapshotEqual(Capture(index, universe), before, "duplicate reject keeps old membership");
        CellKey[] invalidTarget = [F(2, 2), new CellKey((IndexLayer)6, 0, 0)];
        MembershipUpdate invalid = index.SetMembership(e0, invalidTarget);
        Expect(invalid.Status == MembershipChangeStatus.InvalidInput && invalid.Version == version, "invalid layer target rejected atomically");
        Expect(index.Version == version && index.BucketAdds == adds && index.BucketRemoves == removes, "invalid layer reject no counters");
        ExpectSnapshotEqual(Capture(index, universe), before, "invalid layer reject keeps old membership");
        MembershipUpdate wrongOwner = index.SetMembership(new EntityHandle(new WorldSession(111, 9999), 0, 1), accepted);
        Expect(wrongOwner.Status == MembershipChangeStatus.InvalidHandle && wrongOwner.Version == version, "wrong owner rejected atomically");
        ExpectSnapshotEqual(Capture(index, universe), before, "wrong owner reject keeps old membership");
        Expect(index.Version == version && index.BucketAdds == adds && index.BucketRemoves == removes, "all rejects leave counters unchanged");
        var rebuilt = new CellMembershipIndex(world);
        Expect(rebuilt.SetMembership(e1, cells1).Status == MembershipChangeStatus.Applied, "rebuild second entity first");
        Expect(rebuilt.SetMembership(e0, cells0).Status == MembershipChangeStatus.Applied, "rebuild first entity second");
        ExpectSnapshotEqual(Capture(rebuilt, universe), before, "rebuilt formal membership equals original");
        Expect(rebuilt.EntityCount == index.EntityCount && rebuilt.BucketCount == index.BucketCount, "rebuilt counts equal original");
    }

    private static void CheckClearAndEmpty()
    {
        var world = new WorldSession(333, 444);
        var index = new CellMembershipIndex(world);
        var a = new EntityHandle(world, 0, 1);
        var b = new EntityHandle(world, 1, 1);
        CellKey[] cellsA = [F(-1, 0), F(0, 0), K(IndexLayer.Coarse, 0, 0)];
        CellKey[] cellsB = [F(0, 0), F(5, 5)];
        Expect(index.SetMembership(a, cellsA).Status == MembershipChangeStatus.Applied, "clear setup a");
        Expect(index.SetMembership(b, cellsB).Status == MembershipChangeStatus.Applied, "clear setup b");
        long adds = index.BucketAdds;
        long removes = index.BucketRemoves;
        long version = index.Version;
        MembershipUpdate clearA = index.ClearMembership(a);
        Expect(clearA.Status == MembershipChangeStatus.Applied && clearA.AddedCount == 0 && clearA.RemovedCount == cellsA.Length && clearA.Version == version + 1, "clear removes all old cells");
        Expect(index.BucketRemoves - removes == cellsA.Length && index.BucketAdds == adds, "clear counters equal old size");
        ExpectCellMembers(index, F(-1, 0), [], "cleared unique cell empty");
        ExpectCellMembers(index, K(IndexLayer.Coarse, 0, 0), [], "cleared layer cell empty");
        ExpectCellMembers(index, F(0, 0), [b], "shared cell keeps other entity");
        ExpectCellMembers(index, F(5, 5), [b], "other entity untouched");
        Expect(index.EntityCount == 1 && index.BucketCount == 2, "counts after clear");
        MembershipUpdate clearAgain = index.ClearMembership(a);
        Expect(clearAgain.Status == MembershipChangeStatus.Unchanged && clearAgain.Version == index.Version, "clear again unchanged");
        Expect(index.BucketRemoves == removes + cellsA.Length, "clear again no extra removes");
        MembershipUpdate emptySet = index.SetMembership(b, []);
        Expect(emptySet.Status == MembershipChangeStatus.Applied && emptySet.AddedCount == 0 && emptySet.RemovedCount == cellsB.Length, "empty target removes all");
        ExpectCellMembers(index, F(0, 0), [], "empty target shared cell cleared");
        ExpectCellMembers(index, F(5, 5), [], "empty target unique cell cleared");
        Expect(index.EntityCount == 0 && index.BucketCount == 0, "empty target empties index");
        long emptyVersion = index.Version;
        MembershipUpdate newEmpty = index.SetMembership(new EntityHandle(world, 2, 1), []);
        Expect(newEmpty.Status == MembershipChangeStatus.Unchanged && newEmpty.Version == emptyVersion && index.EntityCount == 0 && index.BucketCount == 0, "empty target on new entity no-op");
        MembershipUpdate clearUnknown = index.ClearMembership(new EntityHandle(world, 9, 1));
        Expect(clearUnknown.Status == MembershipChangeStatus.Unchanged && clearUnknown.Version == emptyVersion, "clear unknown entity no-op");
    }

    private static void CheckNegativeControl()
    {
        CellKey[] oldCells = [F(4, 4), F(5, 5)];
        CellKey[] newCells = [F(-4, -4), F(-5, -5)];
        var (added, removed) = OracleDiff(oldCells, newCells);
        Expect(added.Count == 2 && removed.Count == 2, "negative control same count different keys");
        var wrongAdded = new HashSet<CellKey>(added) { oldCells[0] };
        Expect(wrongAdded.Any(cell => oldCells.Contains(cell)), "negative control intersection leak detectable");
        CellKey[] partialOld = [F(0, 0), F(1, 0), F(2, 0)];
        CellKey[] partialNew = [F(2, 0), F(3, 0), F(4, 0)];
        var (partialAdded, partialRemoved) = OracleDiff(partialOld, partialNew);
        Expect(partialAdded.Count + partialRemoved.Count == 4 && partialOld.Length + partialNew.Length == 6, "negative control diff strictly cheaper than full rebuild");
    }
}
