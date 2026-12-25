using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Storage.Handles;

[assembly: InternalsVisibleTo("WorldSpatial.A10")]
[assembly: InternalsVisibleTo("WorldSpatial.A23")]
[assembly: InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.MovementInput
{
    /// <summary>单写者、单世界的实际值写入暂存与批内合并；维护唯一待维护身份、优先原因和最新真实值，不计算格登记或预测。</summary>
    public sealed class MovementInputStore
    {
        private enum SnapshotPhase
        {
            None,
            Preparing,
            Installing,
            Installed
        }

        private readonly struct BackupEntry
        {
            public BackupEntry(bool hadValue, EntitySnapshot value)
            {
                HadValue = hadValue;
                Value = value;
            }

            public bool HadValue { get; }

            public EntitySnapshot Value { get; }
        }

        private readonly EntityHandleStore handles;
        private readonly Dictionary<EntityHandle, EntitySnapshot> publishedStates;
        private readonly Dictionary<EntityHandle, EntitySnapshot> stagedStates;
        private readonly Dictionary<EntityHandle, BackupEntry> backup;
        private readonly Dictionary<EntityHandle, int> pendingIndex;
        private readonly List<PendingMaintenance> pending;
        private bool transactionMode;
        private SnapshotPhase snapshotPhase;
        private bool mayHaveAdditions;

#if C2_ATOMIC_TEST
        /// <summary>仅测试构建：在真实发布快照写入或移除后注入故障。</summary>
        internal Action<EntityHandle>? AfterSnapshotInstallWrite { get; set; }
#endif

        /// <summary>共享既有稳定身份槽表；调用方仍须通过本类提交或撤销本批写入，行映射由 A02 负责。</summary>
        public MovementInputStore(EntityHandleStore handles)
        {
            ArgumentNullException.ThrowIfNull(handles);
            this.handles = handles;
            publishedStates = new Dictionary<EntityHandle, EntitySnapshot>();
            stagedStates = new Dictionary<EntityHandle, EntitySnapshot>();
            backup = new Dictionary<EntityHandle, BackupEntry>();
            pendingIndex = new Dictionary<EntityHandle, int>();
            pending = new List<PendingMaintenance>();
        }

        /// <summary>创建独立的世界会话写入存储；容量仅预分配，不是硬上限。</summary>
        public MovementInputStore(WorldSession owner, int initialCapacity = 16, long generationLimit = long.MaxValue)
            : this(new EntityHandleStore(owner, initialCapacity, generationLimit))
        {
        }

        /// <summary>共享的真实身份槽表；外部读取身份可经此访问，不要绕过本类单独 Commit 或 AbortPending。</summary>
        public EntityHandleStore Handles => handles;

        /// <summary>进入外部批事务：本阶段仅按已受理顺序写入姿态/计划数据，句柄生命周期由调用方统一提交。</summary>
        public void BeginTransaction()
        {
            transactionMode = true;
        }

        /// <summary>退出外部批事务；调用方须在此后提交共享句柄槽表。</summary>
        public void EndTransaction()
        {
            transactionMode = false;
        }

        /// <summary>开启封闭外层快照事务；沿用原暂存区及首写日志，普通局部提交行为不变。</summary>
        internal void BeginSnapshotTransaction()
        {
            if (!transactionMode || snapshotPhase != SnapshotPhase.None || backup.Count != 0 || pending.Count != 0)
            {
                throw new InvalidOperationException("Snapshot transaction requires an empty local batch and an active outer identity transaction.");
            }

            snapshotPhase = SnapshotPhase.Preparing;
        }

        /// <summary>仅安装已经局部提交的写集。直到 Complete，原公开快照仍由首写日志提供。</summary>
        internal void InstallSnapshotTransaction()
        {
            if (snapshotPhase != SnapshotPhase.Preparing || pending.Count != 0)
            {
                throw new InvalidOperationException("Snapshot transaction is not ready to install.");
            }

            if (mayHaveAdditions)
            {
                int additions = 0;
                foreach (KeyValuePair<EntityHandle, BackupEntry> item in backup)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.MovementInputStore.103", 1);
#endif
                    if (!item.Value.HadValue && stagedStates.ContainsKey(item.Key))
                    {
                        additions++;
                    }
                }

                // 仅预留本次实际新增的键，整个写集安装期间无需扩大已发布容器。
                if (additions != 0)
                {
                    publishedStates.EnsureCapacity(checked(publishedStates.Count + additions));
                }
            }

            snapshotPhase = SnapshotPhase.Installing;
            foreach (EntityHandle handle in backup.Keys)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.MovementInputStore.118", 1);
#endif
                if (stagedStates.TryGetValue(handle, out EntitySnapshot current))
                {
                    publishedStates[handle] = current;
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Copy.EntitySnapshot", 1);
#endif
                }
                else if (!publishedStates.Remove(handle))
                {
                    continue;
                }

#if C2_ATOMIC_TEST
                AfterSnapshotInstallWrite?.Invoke(handle);
#endif
            }

            snapshotPhase = SnapshotPhase.Installed;
        }

        /// <summary>仅在外层已经成功时公开安装结果并丢弃首写日志。</summary>
        internal void CompleteSnapshotTransaction()
        {
            if (snapshotPhase != SnapshotPhase.Installed || pending.Count != 0)
            {
                throw new InvalidOperationException("Snapshot transaction was not installed.");
            }

            ClearBatch();
            snapshotPhase = SnapshotPhase.None;
        }

        /// <summary>恢复外层动过的快照；身份槽表的事务仍由其调用方独立处理。</summary>
        internal void RollbackSnapshotTransaction()
        {
            if (snapshotPhase == SnapshotPhase.None)
            {
                throw new InvalidOperationException("No snapshot transaction is active.");
            }

            RestoreBackup(snapshotPhase != SnapshotPhase.Preparing);
            ClearBatch();
            snapshotPhase = SnapshotPhase.None;
        }

        /// <summary>
        /// 为调用方已预留稳定句柄的待创建实体写入初始实际快照；只进入本批暂存区，不发布查询，不重复分配身份。
        /// </summary>
        public WriteStatus CreateReserved(EntityHandle handle, Position initialPosition, ShapeConfig shape)
        {
            if (handle == default || handles.Owner != handle.Owner || handle.Slot < 0 || handle.Generation <= 0 ||
                !IsFinite(initialPosition) || !IsValidShape(shape))
            {
                return WriteStatus.InvalidInput;
            }
            if (stagedStates.ContainsKey(handle))
            {
                return WriteStatus.Conflict;
            }
            Touch(handle);
            mayHaveAdditions = true;
            EntitySnapshot state = new EntitySnapshot(
                initialPosition,
                Rotation.Identity,
                shape,
                false,
                default,
                1,
                1);
            stagedStates[handle] = state;
            RecordPending(handle, MaintenanceReason.Created, true, state);
            return WriteStatus.Queued;
        }

        /// <summary>当前批内不同稳定身份的数量，每个身份至多一项。</summary>
        public int PendingCount => pending.Count;

        /// <summary>按本批首次写入顺序返回待维护项；越界抛出参数异常。</summary>
        public PendingMaintenance GetPending(int index)
        {
            if ((uint)index >= (uint)pending.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            return pending[index];
        }

        /// <summary>查询当前批内指定身份的待维护项；已合并时返回最新原因与真实值。</summary>
        public bool TryGetPending(EntityHandle handle, out PendingMaintenance item)
        {
            if (pendingIndex.Count != 0 && pendingIndex.TryGetValue(handle, out int index))
            {
                item = pending[index];
                return true;
            }
            item = default;
            return false;
        }

        /// <summary>一次复制全部待维护项；容量不足时不写入任何元素并报告所需数量。</summary>
        public bool TryCopyPending(Span<PendingMaintenance> destination, out int required)
        {
            required = pending.Count;
            if (destination.Length < required)
            {
                return false;
            }
            for (int i = 0; i < required; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.MovementInputStore.223", 1);
#endif
                destination[i] = pending[i];
            }
            return true;
        }

        /// <summary>按业务 ID 查询已提交当前活体 Handle；未提交创建与已注销身份查不到。</summary>
        public bool TryFindById(long entityId, out EntityHandle handle)
        {
            return handles.TryFindById(entityId, out handle);
        }

        /// <summary>按完整句柄判活。工作态查暂存表，发布态在安装期间仍以首次写入前的存在性为准。</summary>
        internal bool ContainsEntity(EntityHandle handle, bool latest)
        {
            if (latest)
            {
                return stagedStates.ContainsKey(handle);
            }
            if (snapshotPhase >= SnapshotPhase.Installing && backup.TryGetValue(handle, out BackupEntry previous))
            {
                return previous.HadValue;
            }
            return publishedStates.ContainsKey(handle);
        }

        /// <summary>读取最后一次提交发布的活体快照；待提交写入和已注销身份均不可见。</summary>
        public bool TryGetPublished(EntityHandle handle, out EntitySnapshot state)
        {
            if (snapshotPhase >= SnapshotPhase.Installing && backup.TryGetValue(handle, out BackupEntry previous))
            {
                state = previous.Value;
                return previous.HadValue;
            }

            return publishedStates.TryGetValue(handle, out state);
        }

        /// <summary>仅在当前方法内借读已发布快照所需的受理字段，不向调用方暴露引用。</summary>
        internal bool TryReadAdmissionTransform(EntityHandle handle, out Position position, out ShapeConfig shape,
            out Rotation orientation, out long? motionRevision)
        {
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
            if (snapshotPhase < SnapshotPhase.Installing)
            {
                ref EntitySnapshot published = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(publishedStates, handle);
                if (!Unsafe.IsNullRef(ref published))
                {
                    position = published.Position;
                    shape = published.Shape;
                    orientation = published.Orientation;
                    motionRevision = published.HasMotionPlan ? published.MotionPlan.Revision : null;
                    return true;
                }
                position = default;
                shape = default;
                orientation = Rotation.Identity;
                motionRevision = null;
                return false;
            }
#endif
            // 旧框架及安装期间继续走原发布读，保留原回滚前像语义。
            if (TryGetPublished(handle, out EntitySnapshot state))
            {
                position = state.Position;
                shape = state.Shape;
                orientation = state.Orientation;
                motionRevision = state.HasMotionPlan ? state.MotionPlan.Revision : null;
                return true;
            }
            position = default;
            shape = default;
            orientation = Rotation.Identity;
            motionRevision = null;
            return false;
        }

        /// <summary>读取当前工作区中活体的最新真实快照，包含本批待提交写入；已注销或未创建身份返回 false。</summary>
        public bool TryGetLatest(EntityHandle handle, out EntitySnapshot state)
        {
            return stagedStates.TryGetValue(handle, out state);
        }

        /// <summary>暂存创建；非法位置、非法体型、重复活体业务 ID 或无效行返回默认 Handle，不产生待维护项。</summary>
        public EntityHandle Create(long entityId, Position initialPosition, ShapeConfig shape)
        {
            return Create(entityId, initialPosition, shape, 0);
        }

        /// <summary>带密集行绑定的暂存创建；行归属由 A02 管理，本类只转交身份槽表。</summary>
        public EntityHandle Create(long entityId, Position initialPosition, ShapeConfig shape, int row)
        {
            if (!IsFinite(initialPosition) || !IsValidShape(shape) || row < 0)
            {
                return default;
            }
            EnsureSnapshotWritable();
            EntityHandle handle = handles.StageCreate(entityId, row);
            if (handle == default)
            {
                return default;
            }
            Touch(handle);
            mayHaveAdditions = true;
            EntitySnapshot state = new EntitySnapshot(
                initialPosition,
                Rotation.Identity,
                shape,
                false,
                default,
                1,
                1);
            stagedStates[handle] = state;
            RecordPending(handle, MaintenanceReason.Created, true, state);
            return handle;
        }

        /// <summary>暂存注销；已注销或旧世代 Handle 返回 InvalidHandle，本批保留独立 Removed 待维护项。</summary>
        public WriteStatus Remove(EntityHandle handle)
        {
            if (!IsLive(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            EnsureSnapshotWritable();
            if (!transactionMode && !handles.StageRemove(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            EntitySnapshot state = stagedStates[handle];
            Touch(handle);
            stagedStates.Remove(handle);
            RecordPending(handle, MaintenanceReason.Removed, false, state);
            return WriteStatus.Queued;
        }

        /// <summary>只写实际坐标并保留原运动计划；每次受理推进姿态版本，同一身份同批合并为一项 Position 待维护。</summary>
        public WriteStatus SetPosition(EntityHandle handle, Position position)
        {
            return SetPosition(handle, position, 1);
        }

        /// <summary>提交一个已合并的坐标段：真实写入一次，姿态版本保留每次有效受理的增量。</summary>
        internal WriteStatus SetPosition(EntityHandle handle, Position position, int acceptedWriteCount)
        {
            if (!transactionMode && !handles.TryResolveWritable(handle, out _))
            {
                return WriteStatus.InvalidHandle;
            }
            return WritePositionSnapshot(handle, position, acceptedWriteCount, clearMotion: false);
        }

        /// <summary>只替换有限单位四元数朝向；固定位置也推进姿态版本，并保留原坐标、体型与运动计划。</summary>
        public WriteStatus SetOrientation(EntityHandle handle, Rotation orientation)
        {
            if (!IsLive(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            if (!IsValidRotation(orientation))
            {
                return WriteStatus.InvalidInput;
            }
            Touch(handle);
            EntitySnapshot previous = stagedStates[handle];
            EntitySnapshot state = previous with
            {
                Orientation = orientation,
                PoseVersion = previous.PoseVersion + 1
            };
            stagedStates[handle] = state;
            RecordPending(handle, MaintenanceReason.Orientation, true, state);
            return WriteStatus.Queued;
        }

        /// <summary>替换有效体型并推进体型版本；即使坐标未动也登记 Shape 待维护，不改变位姿与运动计划。</summary>
        public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
        {
            if (!IsLive(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            if (!IsValidShape(shape))
            {
                return WriteStatus.InvalidInput;
            }
            Touch(handle);
            EntitySnapshot previous = stagedStates[handle];
            EntitySnapshot state = previous with
            {
                Shape = shape,
                ShapeVersion = previous.ShapeVersion + 1
            };
            stagedStates[handle] = state;
            RecordPending(handle, MaintenanceReason.Shape, true, state);
            return WriteStatus.Queued;
        }

        /// <summary>替换运动计划并标记 Motion 待维护；不修改当前实际坐标、朝向、体型或姿态版本。</summary>
        public WriteStatus SetMotion(EntityHandle handle, MotionPlan plan)
        {
            if ((!transactionMode && !handles.TryResolveWritable(handle, out _)) ||
                !stagedStates.TryGetValue(handle, out EntitySnapshot previous))
            {
                return WriteStatus.InvalidHandle;
            }
            if (!IsValidMotion(plan))
            {
                return WriteStatus.InvalidInput;
            }
            Touch(handle, in previous);
            EntitySnapshot state = previous with
            {
                HasMotionPlan = true,
                MotionPlan = plan
            };
            stagedStates[handle] = state;
            RecordPending(handle, MaintenanceReason.Motion, true, state);
            return WriteStatus.Queued;
        }

        /// <summary>清除可信运动计划并标记最高优先级的 ForcedChange；不改变实际位姿，后续普通坐标写入不恢复也不降级该原因。</summary>
        public WriteStatus InvalidateMotion(EntityHandle handle)
        {
            if (!IsLive(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            Touch(handle);
            EntitySnapshot previous = stagedStates[handle];
            EntitySnapshot state = previous with
            {
                HasMotionPlan = false,
                MotionPlan = default
            };
            stagedStates[handle] = state;
            RecordPending(handle, MaintenanceReason.ForcedChange, true, state);
            return WriteStatus.Queued;
        }

        /// <summary>实际重核后写入末坐标并清除旧计划。仅在封闭快照事务中合并两次暂存写。</summary>
        internal WriteStatus SetPositionAndInvalidateMotion(EntityHandle handle, Position position, int acceptedWriteCount)
        {
            if (!transactionMode || snapshotPhase != SnapshotPhase.Preparing)
            {
                WriteStatus written = SetPosition(handle, position, acceptedWriteCount);
                if (written != WriteStatus.Queued)
                {
                    return written;
                }
                WriteStatus invalidated = InvalidateMotion(handle);
                if (invalidated != WriteStatus.Queued)
                {
                    AbortPending();
                }
                return invalidated;
            }

            return WritePositionSnapshot(handle, position, acceptedWriteCount, clearMotion: true);
        }

        /// <summary>先保留完整句柄的首写前像，再写入末坐标。仅实际重核要求撤销计划时清除运动信息。</summary>
        private WriteStatus WritePositionSnapshot(EntityHandle handle, Position position, int acceptedWriteCount,
            bool clearMotion, bool recordPending = true)
        {
            EntitySnapshot state;
            {
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
                // 借用期间不增删 stagedStates，也不调用外部代码。Touch 只向独立的 backup 表记账。
                ref EntitySnapshot previous = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(stagedStates, handle);
                if (Unsafe.IsNullRef(ref previous))
#else
                if (!stagedStates.TryGetValue(handle, out EntitySnapshot previous))
#endif
                {
                    return WriteStatus.InvalidHandle;
                }
                if (acceptedWriteCount <= 0 || !IsFinite(position))
                {
                    return WriteStatus.InvalidInput;
                }
                Touch(handle, in previous);
                state = previous with
                {
                    Position = position,
                    PoseVersion = previous.PoseVersion + acceptedWriteCount,
                    HasMotionPlan = !clearMotion && previous.HasMotionPlan,
                    MotionPlan = clearMotion ? default : previous.MotionPlan
                };
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
                previous = state;
#else
                stagedStates[handle] = state;
#endif
            }
            if (recordPending)
            {
                RecordPending(handle, clearMotion ? MaintenanceReason.ForcedChange : MaintenanceReason.Position, true, state);
            }
            return WriteStatus.Queued;
        }

        /// <summary>普通采样成功后局部提交。封闭准备期的两个维护容器均已预热且为空时，省去登记和空提交。</summary>
        internal WriteStatus WriteAndCommitSample(EntityHandle handle, Position position, int acceptedWriteCount,
            bool keepMotion, bool hasWorkingSnapshot)
        {
            WriteStatus status;
            // 封闭事务中两个写入口都只写一次快照。空且已预热时，在传递整份快照给维护队列前跳过登记。
            if (hasWorkingSnapshot && transactionMode && snapshotPhase == SnapshotPhase.Preparing
                && pending.Count == 0 && pendingIndex.Count == 0 && pending.Capacity > 0 && pendingIndex.EnsureCapacity(0) > 0)
            {
                // Touch 已检查可写并保留首写前像。此处不登记待维护项，外层仍负责安装或回滚。
                return WritePositionSnapshot(handle, position, acceptedWriteCount, clearMotion: !keepMotion, recordPending: false);
            }
            else
            {
                status = keepMotion
                    ? SetPosition(handle, position, acceptedWriteCount)
                    : SetPositionAndInvalidateMotion(handle, position, acceptedWriteCount);
            }
            if (status == WriteStatus.Queued)
            {
                Commit();
            }
            return status;
        }

        /// <summary>发布本批工作值并提交身份槽表；清空已被本批消费的待维护项，下一批写入从新边界重新登记。</summary>
        public void Commit()
        {
            if (snapshotPhase != SnapshotPhase.None)
            {
                EnsureSnapshotWritable();
                // 保留外层首次旧值，只清已经处理的局部待维护项。
                ClearPending();
                return;
            }

            if (!transactionMode)
            {
                handles.Commit();
            }
            foreach (KeyValuePair<EntityHandle, BackupEntry> item in backup)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.MovementInputStore.432", 1);
#endif
                if (stagedStates.TryGetValue(item.Key, out EntitySnapshot current))
                {
                    publishedStates[item.Key] = current;
                }
                else
                {
                    publishedStates.Remove(item.Key);
                }
            }
            ClearBatch();
        }

        /// <summary>丢弃本批全部写入、创建、注销和待维护项并恢复上次已发布快照；已发出的代次不回收。</summary>
        public void AbortPending()
        {
            if (snapshotPhase != SnapshotPhase.None)
            {
                RollbackSnapshotTransaction();
                handles.AbortPending();
                return;
            }

            RestoreBackup(false);
            handles.AbortPending();
            ClearBatch();
        }

        private void RestoreBackup(bool restorePublished)
        {
            foreach (KeyValuePair<EntityHandle, BackupEntry> item in backup)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.MovementInputStore.463", 1);
#endif
                if (item.Value.HadValue)
                {
                    stagedStates[item.Key] = item.Value.Value;
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Failure.Copy.StagedSnapshot", 1);
#endif
                    if (restorePublished)
                    {
                        publishedStates[item.Key] = item.Value.Value;
#if C2_ATOMIC_TEST
                        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Failure.Copy.PublishedSnapshot", 1);
#endif
                    }
                }
                else
                {
                    stagedStates.Remove(item.Key);
                    if (restorePublished)
                    {
                        publishedStates.Remove(item.Key);
                    }
                }
            }
        }

        private void EnsureSnapshotWritable()
        {
            if (snapshotPhase >= SnapshotPhase.Installing)
            {
                throw new InvalidOperationException("Snapshot installation has sealed the working batch.");
            }
        }

        /// <summary>复用已确认活体的工作快照，仅首写留前像，同批创建时保留原先的缺失记录。</summary>
        private void Touch(EntityHandle handle, in EntitySnapshot previous)
        {
            EnsureSnapshotWritable();
            if (!backup.TryAdd(handle, new BackupEntry(true, previous)))
            {
                return;
            }
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Journal.PoseBackup", 1);
#endif
        }

        private void Touch(EntityHandle handle)
        {
            EnsureSnapshotWritable();
            if (backup.ContainsKey(handle))
            {
                return;
            }
            bool hadValue = stagedStates.TryGetValue(handle, out EntitySnapshot previous);
            backup.Add(handle, new BackupEntry(hadValue, previous));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Journal.PoseBackup", 1);
#endif
        }

        private void RecordPending(EntityHandle handle, MaintenanceReason reason, bool alive, EntitySnapshot state)
        {
            if (pendingIndex.Count != 0 && pendingIndex.TryGetValue(handle, out int index))
            {
                PendingMaintenance previous = pending[index];
                MaintenanceReason merged = (int)reason > (int)previous.Reason ? reason : previous.Reason;
                pending[index] = new PendingMaintenance(handle, merged, alive, state);
                return;
            }
            pendingIndex.Add(handle, pending.Count);
            pending.Add(new PendingMaintenance(handle, reason, alive, state));
        }

        private void ClearBatch()
        {
            backup.Clear();
            mayHaveAdditions = false;
            ClearPending();
        }

        private void ClearPending()
        {
            pending.Clear();
            pendingIndex.Clear();
        }

        private bool IsLive(EntityHandle handle)
        {
            if (transactionMode)
            {
                return stagedStates.ContainsKey(handle);
            }
            return handles.TryResolveWritable(handle, out _) && stagedStates.ContainsKey(handle);
        }

        private static bool IsFinite(Position position)
        {
            return double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z);
        }

        private static bool IsValidShape(ShapeConfig shape)
        {
            if (!IsFinite(shape.LocalCenter) || !IsFinite(shape.Size) ||
                !double.IsFinite(shape.Radius) || !double.IsFinite(shape.Height))
            {
                return false;
            }
            switch (shape.Kind)
            {
                case ShapeKind.Box:
                    return shape.Size.X > 0 && shape.Size.Y > 0 && shape.Size.Z > 0;
                case ShapeKind.Sphere:
                    return shape.Radius > 0;
                case ShapeKind.Capsule:
                    return shape.Radius > 0 && shape.Height > 0;
                default:
                    return false;
            }
        }

        private static bool IsValidRotation(Rotation rotation)
        {
            if (!double.IsFinite(rotation.X) || !double.IsFinite(rotation.Y) ||
                !double.IsFinite(rotation.Z) || !double.IsFinite(rotation.W))
            {
                return false;
            }
            double normSq = rotation.X * rotation.X + rotation.Y * rotation.Y +
                rotation.Z * rotation.Z + rotation.W * rotation.W;
            return double.IsFinite(normSq) && Math.Abs(normSq - 1.0) <= 1e-6;
        }

        private static bool IsValidMotion(MotionPlan plan)
        {
            return IsFinite(plan.VelocityPerSecond) &&
                plan.ValidUntilTick >= 0 &&
                (plan.Trust == MotionTrust.InstantaneousOnly || plan.Trust == MotionTrust.GuaranteedLinear);
        }
    }
}
