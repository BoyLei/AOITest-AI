using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Storage.Handles;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>独立 I01 真实 A01 预留身份隔离、撤销作废与发号水位；不检查 I02 新身份安装。</summary>
    internal static class I01Case
    {
        internal static void Run(Action<string, bool, string> check)
        {
            ArgumentNullException.ThrowIfNull(check);
            var owner = new WorldSession(501, 79);
            var store = new EntityHandleStore(owner, 0);
            EntityHandle first = store.StageCreate(707, 3);
            EntityHandle neighbor = store.StageCreate(708, 6);
            check("P-I01.SEED", first.Owner == owner && first.Generation > 0 && neighbor.Owner == owner &&
                neighbor.Generation > 0 && first.Slot != neighbor.Slot, "two real seed handles");
            store.Commit();
            check("P-I01.SEED_COMMITTED", store.Count == 2 && Committed(store, first, 3) &&
                Committed(store, neighbor, 6), "seed rows only; no replacement commit evaluated");
            check("P-I01.SAME_ID_REMOVE", store.StageRemove(first), "remove old identity in working layer");
            EntityHandle pending = store.StageCreate(707, 17);
            check("P-I01.SAME_SLOT_NEW_GENERATION", pending.Owner == owner && pending.Slot == first.Slot &&
                pending.Generation > first.Generation && pending != first, "same business ID reserved on same live slot");
            check("P-I01.CANDIDATE_WRITABLE", Writable(store, pending, 17), "pending row17");
            check("N-I01.COMMITTED_ID_ISOLATED", Find(store, 707, first), "old committed ID still resolves to gen1, not pending");
            check("N-I01.CANDIDATE_NOT_READABLE", Committed(store, pending, -1), "candidate must not leak to committed reader");
            check("P-I01.OLD_ROW_ISOLATED", Committed(store, first, 3) && Writable(store, first, -1) &&
                store.Count == 2, "old committed row and count preserved, old working write denied");
            check("P-I01.RECORDED_ROWS", Recorded(store, first, 3) && Recorded(store, pending, 17),
                "pre-abort recorded old and new row identities");
            check("P-I01.NEIGHBOR_INTACT", Find(store, 708, neighbor) && Committed(store, neighbor, 6) &&
                Writable(store, neighbor, 6), "same batch untouched neighbor");
            check("P-I01.REJECT_DUPLICATE_WORKING", store.StageCreate(707, 18) == default && !store.StageRemove(first),
                "working candidate owns ID; old handle cannot write or remove");
            check("P-I01.REJECT_INVALID_ROW", store.StageCreate(900, -1) == default && Find(store, 900, default),
                "invalid row cannot reserve or publish");

            store.AbortPending();
            check("P-I01.ABORT_OLD_WRITABLE", Writable(store, first, 3) && Committed(store, first, 3) &&
                Find(store, 707, first) && store.Count == 2, "Abort restores old writable row, not candidate");
            check("P-I01.ABORT_STALE_REJECT", Writable(store, pending, -1) && Committed(store, pending, -1) &&
                Recorded(store, pending, -1) && !store.StageRemove(pending), "aborted candidate rejected across paths");
            check("P-I01.REPEAT_REMOVE_AFTER_ABORT", store.StageRemove(first), "old identity writable again");
            EntityHandle retry = store.StageCreate(707, 21);
            check("N-I01.ABORT_GENERATION_BURN", retry.Slot == pending.Slot && retry.Generation > pending.Generation &&
                retry != pending && retry.Owner == owner, "already issued pending gen permanently burned");
            check("P-I01.RETRY_STALE_NOT_REVIVED", Writable(store, pending, -1) && !store.StageRemove(pending) &&
                Writable(store, retry, 21) && Committed(store, retry, -1), "next candidate cannot reactivate aborted handle");
            check("P-I01.RETRY_OLD_NEIGHBOR", Find(store, 707, first) && Find(store, 708, neighbor) &&
                Committed(store, neighbor, 6), "published identities unchanged");
            store.AbortPending();

            check("P-I01.CROSS_ID_REMOVE", store.StageRemove(first), "cross-ID row reuse pending");
            EntityHandle cross = store.StageCreate(900, 22);
            check("P-I01.CROSS_ID_SLOT_REUSE", cross.Slot == first.Slot && cross.Generation > retry.Generation &&
                cross != retry && cross.Owner == owner, "same slot different external business key");
            check("P-I01.CROSS_ID_PUBLISHED_ISOLATION", Find(store, 707, first) && Find(store, 900, default) &&
                Committed(store, first, 3) && Committed(store, cross, -1) && Writable(store, cross, 22),
                "cross-ID working mapping cannot replace old published ID");
            store.AbortPending();
            check("P-I01.CROSS_ID_ABORT", Find(store, 707, first) && Find(store, 900, default) &&
                Writable(store, first, 3) && Writable(store, cross, -1) && Recorded(store, cross, -1),
                "cross-ID pending reservation permanently stale");

            EntityHandle fresh = store.StageCreate(901, 30);
            check("P-I01.FRESH_PENDING_ONLY", fresh.Owner == owner && fresh.Generation > 0 && fresh.Slot != first.Slot &&
                fresh.Slot != neighbor.Slot && Writable(store, fresh, 30) && Committed(store, fresh, -1) &&
                Find(store, 901, default) && store.Count == 2, "new unrelated ID writable but not readable");
            check("P-I01.FRESH_CANCEL", store.StageRemove(fresh) && !store.StageRemove(fresh) &&
                Writable(store, fresh, -1) && Committed(store, fresh, -1), "net canceled birth not writable");
            store.Commit();
            check("P-I01.NET_CANCEL_UNPUBLISHED", Find(store, 901, default) && store.Count == 2 &&
                Committed(store, fresh, -1) && Recorded(store, fresh, -1), "net cancellation has no published identity");
            EntityHandle freshRetry = store.StageCreate(901, 31);
            check("P-I01.NET_CANCEL_BURNS_GENERATION", freshRetry.Owner == owner && freshRetry.Slot == fresh.Slot &&
                freshRetry.Generation > fresh.Generation && Writable(store, fresh, -1), "net-canceled issued identity not reused");
            store.AbortPending();
            check("P-I01.NET_CANCEL_RETRY_ABORT", Find(store, 901, default) && Writable(store, freshRetry, -1) &&
                Writable(store, first, 3) && Writable(store, neighbor, 6), "all previously committed live rows unchanged");

            var foreign = new EntityHandle(new WorldSession(502, 79), first.Slot, first.Generation);
            var otherSession = new EntityHandle(new WorldSession(501, 80), first.Slot, first.Generation);
            check("P-I01.BAD_WORLD", Committed(store, foreign, -1) && Writable(store, foreign, -1) &&
                !store.StageRemove(foreign), "world checked separately");
            check("P-I01.BAD_SESSION", Committed(store, otherSession, -1) && Writable(store, otherSession, -1) &&
                !store.StageRemove(otherSession), "session checked separately");
            var badGeneration = new EntityHandle(owner, first.Slot, 0);
            var badSlot = new EntityHandle(owner, -1, first.Generation);
            check("P-I01.BAD_GENERATION_SLOT", Committed(store, badGeneration, -1) &&
                Writable(store, badGeneration, -1) && !store.StageRemove(badGeneration) &&
                Committed(store, badSlot, -1) && Writable(store, badSlot, -1) && !store.StageRemove(badSlot),
                "negative slot/zero generation rejected real paths");
            check("P-I01.DEFAULT_HANDLE", Committed(store, default, -1) && Writable(store, default, -1) &&
                !store.StageRemove(default), "default identity invalid");

            // 小代次上限模拟长期耗尽，不需接触内部字段或伪造水位。
            var limited = new EntityHandleStore(owner, 0, 2);
            EntityHandle low = limited.StageCreate(2001, 1);
            limited.Commit();
            check("P-I01.LIMIT_SEED", low.Owner == owner && low.Generation == 1 && Find(limited, 2001, low),
                "initial generation1; configured inclusive upper limit2");
            check("P-I01.LIMIT_REMOVE", limited.StageRemove(low), "stage removal to reserve upper generation");
            EntityHandle upper = limited.StageCreate(2001, 2);
            check("P-I01.LIMIT_INCLUSIVE", upper.Slot == low.Slot && upper.Generation == 2 &&
                Writable(limited, upper, 2) && Committed(limited, upper, -1), "max allowed generation issued once");
            limited.AbortPending();
            check("P-I01.LIMIT_ABORT_OLD", Find(limited, 2001, low) && Writable(limited, low, 1) &&
                Writable(limited, upper, -1), "abort preserves old row but max generation burned");
            check("P-I01.LIMIT_REMOVE_AGAIN", limited.StageRemove(low), "retry after exhaustion");
            EntityHandle spill = limited.StageCreate(2001, 3);
            check("P-I01.LIMIT_NEW_SLOT", spill.Slot != low.Slot && spill.Generation == 1 &&
                spill.Owner == owner && Writable(limited, spill, 3), "retired full slot never wraps");
            check("P-I01.LIMIT_PRECOMMIT_LOOKUP", Find(limited, 2001, low) && Committed(limited, low, 1) &&
                Committed(limited, spill, -1) && Writable(limited, upper, -1), "old mapping remains, retired generation stays dead");
            limited.AbortPending();
            check("P-I01.LIMIT_SECOND_REMOVE", limited.StageRemove(low), "retry second free slot");
            EntityHandle spillUpper = limited.StageCreate(2001, 4);
            check("P-I01.LIMIT_SECOND_SLOT_BURN", spillUpper.Slot == spill.Slot && spillUpper.Generation == 2 &&
                spillUpper != spill && Writable(limited, spill, -1), "aborted generation1 burns next slot too");
            limited.AbortPending();
            check("P-I01.LIMIT_THIRD_REMOVE", limited.StageRemove(low), "retry after second slot exhausted");
            EntityHandle third = limited.StageCreate(2001, 5);
            check("P-I01.LIMIT_TWO_RETIRED", third.Slot != low.Slot && third.Slot != spill.Slot &&
                third.Generation == 1 && Writable(limited, upper, -1) && Writable(limited, spillUpper, -1),
                "both exhausted slots not reused; new slot generation1");
            limited.AbortPending();
            check("P-I01.LIMIT_FINAL_ABORT", limited.Count == 1 && Find(limited, 2001, low) &&
                Committed(limited, low, 1) && Writable(limited, low, 1) &&
                Writable(limited, upper, -1) && Writable(limited, spill, -1) &&
                Writable(limited, spillUpper, -1) && Writable(limited, third, -1),
                "all candidate generations stale, original committed row unchanged");
        }

        private static bool Find(EntityHandleStore store, long id, EntityHandle expected)
        {
            bool found = store.TryFindById(id, out EntityHandle actual);
            return found == (expected != default) && actual == expected;
        }

        private static bool Committed(EntityHandleStore store, EntityHandle handle, int expectedRow)
        {
            bool found = store.TryResolveCommitted(handle, out int actualRow);
            return found == (expectedRow >= 0) && actualRow == expectedRow;
        }

        private static bool Writable(EntityHandleStore store, EntityHandle handle, int expectedRow)
        {
            bool found = store.TryResolveWritable(handle, out int actualRow);
            return found == (expectedRow >= 0) && actualRow == expectedRow;
        }

        private static bool Recorded(EntityHandleStore store, EntityHandle handle, int expectedRow)
        {
            bool found = store.TryResolveRecordedRow(handle, out int actualRow);
            return found == (expectedRow >= 0) && actualRow == expectedRow;
        }
    }
}
