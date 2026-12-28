using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Storage.Handles;
using StateRow = WorldSpatial.V1.MovementInput.EntitySnapshot.StateRow;

[assembly: InternalsVisibleTo("WorldSpatial.A10")]
[assembly: InternalsVisibleTo("WorldSpatial.A23")]
[assembly: InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.MovementInput
{
    /// <summary>单写者、单世界的实际值写入暂存与批内合并；维护唯一待维护身份、优先原因和最新真实值，不计算格登记或预测。</summary>
    public sealed class MovementInputStore
    {
        private readonly EntityHandleStore handles;
        private readonly int initialCapacity;
        private StateTable publishedStates;
        private readonly StateTable stagedStates;
        private readonly Dictionary<EntityHandle, int> pendingIndex;
        private readonly List<PendingMaintenance> pending;
        private bool transactionMode;

#if C2_ATOMIC_TEST
        /// <summary>仅测试构建：在真实发布快照写入或移除后注入故障。</summary>
        internal Action<EntityHandle>? AfterSnapshotInstallWrite { get; set; }
#endif

        /// <summary>共享既有稳定身份槽表；调用方仍须通过本类提交或撤销本批写入，行映射由 A02 负责。</summary>
        public MovementInputStore(EntityHandleStore handles)
        {
            if (handles is null) throw new ArgumentNullException(nameof(handles));
            this.handles = handles;
            publishedStates = new StateTable(handles.Owner);
            stagedStates = new StateTable(handles.Owner);
            pendingIndex = new Dictionary<EntityHandle, int>();
            pending = new List<PendingMaintenance>();
        }

        /// <summary>仅空的 PointFirst 封闭宿主使用。受理队列独立，写期外不调用暂存写，闭写失败即废弃世界。</summary>
        internal void UseClosedPointState()
        {
            if (transactionMode || pending.Count != 0 || pendingIndex.Count != 0
                || publishedStates.Count != 0 || stagedStates.Count != 0)
            {
                throw new InvalidOperationException();
            }
            stagedStates.UseClosed(initialCapacity);
            publishedStates = stagedStates;
        }

        /// <summary>创建独立的世界会话写入存储；容量仅预分配，不是硬上限。</summary>
        public MovementInputStore(WorldSession owner, int initialCapacity = 16, long generationLimit = long.MaxValue)
            : this(new EntityHandleStore(owner, initialCapacity, generationLimit))
        {
            this.initialCapacity = initialCapacity;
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

        internal void BeginSnapshotTransaction() { }
        internal void InstallSnapshotTransaction() { }
        internal void CompleteSnapshotTransaction() { }
        internal void RollbackSnapshotTransaction() { }

        /// <summary>
        /// 为调用方已预留稳定句柄的待创建实体写入初始实际快照；只进入本批暂存区，不发布查询，不重复分配身份。
        /// </summary>
        public WriteStatus CreateReserved(EntityHandle handle, Position initialPosition, ShapeConfig shape)
            => CreateReservedFinal(handle, initialPosition, Rotation.Identity, shape);

        internal WriteStatus CreateReservedFinal(EntityHandle handle, Position initialPosition, Rotation orientation, ShapeConfig shape)
        {
            if (handle == default || handles.Owner != handle.Owner || handle.Slot < 0 || handle.Generation <= 0 ||
                !IsFinite(initialPosition) || !IsValidRotation(orientation) || !IsValidShape(shape))
            {
                return WriteStatus.InvalidInput;
            }
            if (stagedStates.ContainsKey(handle))
            {
                return WriteStatus.Conflict;
            }
            EntitySnapshot state = new EntitySnapshot(
                initialPosition,
                orientation,
                shape,
                false,
                default,
                1,
                1);
            stagedStates[handle] = state.Row;
            if (transactionMode && !ReferenceEquals(publishedStates, stagedStates))
            {
                publishedStates[handle] = state.Row;
            }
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
            return publishedStates.ContainsKey(handle);
        }

        /// <summary>读取最后一次提交发布的活体快照；待提交写入和已注销身份均不可见。</summary>
        public bool TryGetPublished(EntityHandle handle, out EntitySnapshot state)
        {
            return TryRead(publishedStates, handle, out state);
        }

        private static bool TryRead(StateTable states, EntityHandle handle, out EntitySnapshot state)
        {
            if (states.ordinary == null)
            {
                int index = states.Find(handle);
                if (index < 0)
                {
                    state = default;
                    return false;
                }
                state = states.values[index].Snapshot();
                return true;
            }
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
            ref StateRow row = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(states.ordinary, handle);
            if (!Unsafe.IsNullRef(ref row))
#else
            if (states.TryGetValue(handle, out StateRow row))
#endif
            {
                state = row.Snapshot();
                return true;
            }
            state = default;
            return false;
        }

        /// <summary>仅在当前方法内借读已发布快照所需的受理字段，不向调用方暴露引用。</summary>
        internal bool TryReadFinalAdmission(EntityHandle handle, bool skipPoint, bool skipShape, bool skipOrientation, out Position position, out ShapeConfig shape, out Rotation orientation)
        {
            if (publishedStates.ordinary == null)
            {
                int index=publishedStates.Find(handle);
                if(index>=0)
                {
                    ref readonly StateRow row=ref publishedStates.values[index];
                    position=skipPoint?default:row.Position;
                    shape=skipShape?default:row.Shape; orientation=skipOrientation?default:row.Orientation;
                    return true;
                }
                position=default;shape=default;orientation=Rotation.Identity;return false;
            }
            return TryReadAdmissionTransform(handle,out position,out shape,out orientation,out _);
        }

        internal bool TryReadAdmissionTransform(EntityHandle handle, out Position position, out ShapeConfig shape,
            out Rotation orientation, out long? motionRevision)
        {
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
            {
                var dictionary = publishedStates.ordinary;
                int index = dictionary == null ? publishedStates.Find(handle) : -1;
                ref StateRow published = ref (dictionary != null
                    ? ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(dictionary, handle)
                    : ref (index >= 0 ? ref publishedStates.values[index] : ref Unsafe.NullRef<StateRow>()));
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
#else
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
#endif
        }

#if AOI_INTEREST_R2
        // 仅供封闭点流同步读取当前行。写入前用完，禁止缓存或作为公开快照返回。
        internal ReadOnlySpan<StateRow> ReadClosedRow(EntityHandle handle, out int index)
        {
            index = stagedStates.Find(handle);
            return index < 0 ? default : stagedStates.values.AsSpan(index, 1);
        }
#endif

        /// <summary>读取当前工作区中活体的最新真实快照，包含本批待提交写入；已注销或未创建身份返回 false。</summary>
        public bool TryGetLatest(EntityHandle handle, out EntitySnapshot state)
        {
            return TryRead(stagedStates, handle, out state);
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
            EntityHandle handle = handles.StageCreate(entityId, row);
            if (handle == default)
            {
                return default;
            }
            EntitySnapshot state = new EntitySnapshot(
                initialPosition,
                Rotation.Identity,
                shape,
                false,
                default,
                1,
                1);
            stagedStates[handle] = state.Row;
            if (transactionMode && !ReferenceEquals(publishedStates, stagedStates))
            {
                publishedStates[handle] = state.Row;
            }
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
            if (!transactionMode && !handles.StageRemove(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            EntitySnapshot state = stagedStates[handle].Snapshot();
            stagedStates.Remove(handle);
            if (transactionMode && !ReferenceEquals(publishedStates, stagedStates))
            {
                publishedStates.Remove(handle);
            }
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
            EntitySnapshot previous = stagedStates[handle].Snapshot();
            EntitySnapshot state = previous with
            {
                Orientation = orientation,
                PoseVersion = previous.PoseVersion + 1
            };
            stagedStates[handle] = state.Row;
            if (transactionMode && !ReferenceEquals(publishedStates, stagedStates))
            {
                publishedStates[handle] = state.Row;
            }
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
            EntitySnapshot previous = stagedStates[handle].Snapshot();
            EntitySnapshot state = previous with
            {
                Shape = shape,
                ShapeVersion = previous.ShapeVersion + 1
            };
            stagedStates[handle] = state.Row;
            if (transactionMode && !ReferenceEquals(publishedStates, stagedStates))
            {
                publishedStates[handle] = state.Row;
            }
            RecordPending(handle, MaintenanceReason.Shape, true, state);
            return WriteStatus.Queued;
        }

#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
        // Closed ordinary cold rows have already passed public full-transform admission. No
        // geometry/maintenance queues are owned by this data write; validate the complete key.
        internal WriteStatus WriteAndCommitColdFinal(EntityHandle handle, Position position, Rotation orientation, ShapeConfig shape)
        {
            if (transactionMode && stagedStates.ordinary == null && ReferenceEquals(publishedStates, stagedStates)
                && pending.Count == 0 && pendingIndex.Count == 0)
            {
                int index=stagedStates.Find(handle);
                if (index<0 || !stagedStates.ExactRow(index,handle)) return WriteStatus.InvalidHandle;
                ref StateRow row=ref stagedStates.values[index];
                bool pose=row.Position!=position || row.Orientation!=orientation;
                bool changedShape=row.Shape!=shape;
                if (!pose && !changedShape) return WriteStatus.Queued;
                long poseVersion=checked(row.PoseVersion+(pose?1:0));
                long shapeVersion=checked(row.ShapeVersion+(changedShape?1:0));
                if (pose) { row.Position=position; row.Orientation=orientation; row.PoseVersion=poseVersion; }
                if (changedShape) { row.Shape=shape; row.ShapeVersion=shapeVersion; }
                if (row.HasMotionPlan) { row.HasMotionPlan=false; row.MotionPlan=default; }
                return WriteStatus.Queued;
            }
            WriteStatus status=ApplyEffectiveTransform(handle,position,orientation,shape,clearMotion:true);
            if (status==WriteStatus.Queued) Commit();
            return status;
        }
#endif

        // Apply one effective final snapshot, independently of how many caller writes were accepted.
        // Invoked only from the closed manager after actual geometry has accepted the corresponding final pose.
        internal WriteStatus ApplyEffectiveTransform(EntityHandle handle, Position position, Rotation orientation, ShapeConfig shape, bool clearMotion)
        {
            if (!transactionMode || !TryGetLatest(handle, out EntitySnapshot previous)) return WriteStatus.InvalidHandle;
            if (!IsFinite(position) || !IsValidRotation(orientation) || !IsValidShape(shape)) return WriteStatus.InvalidInput;
            bool poseChanged = previous.Position != position || previous.Orientation != orientation;
            bool shapeChanged = previous.Shape != shape;
            if (!poseChanged && !shapeChanged) return WriteStatus.Queued;
            EntitySnapshot state = new EntitySnapshot(position, orientation, shape,
                !clearMotion && previous.HasMotionPlan, clearMotion ? default : previous.MotionPlan,
                previous.PoseVersion + (poseChanged ? 1 : 0), previous.ShapeVersion + (shapeChanged ? 1 : 0));
            stagedStates[handle] = state.Row;
            if (!ReferenceEquals(publishedStates, stagedStates)) publishedStates[handle] = state.Row;
            RecordPending(handle, shapeChanged ? MaintenanceReason.Shape : MaintenanceReason.Orientation, true, state);
            return WriteStatus.Queued;
        }

        /// <summary>替换运动计划并标记 Motion 待维护；不修改当前实际坐标、朝向、体型或姿态版本。</summary>
        public WriteStatus SetMotion(EntityHandle handle, MotionPlan plan)
        {
            if ((!transactionMode && !handles.TryResolveWritable(handle, out _)) ||
                !TryGetLatest(handle, out EntitySnapshot previous))
            {
                return WriteStatus.InvalidHandle;
            }
            if (!IsValidMotion(plan))
            {
                return WriteStatus.InvalidInput;
            }
            EntitySnapshot state = previous with
            {
                HasMotionPlan = true,
                MotionPlan = plan
            };
            stagedStates[handle] = state.Row;
            if (transactionMode && !ReferenceEquals(publishedStates, stagedStates))
            {
                publishedStates[handle] = state.Row;
            }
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
            EntitySnapshot previous = stagedStates[handle].Snapshot();
            EntitySnapshot state = previous with
            {
                HasMotionPlan = false,
                MotionPlan = default
            };
            stagedStates[handle] = state.Row;
            if (transactionMode && !ReferenceEquals(publishedStates, stagedStates))
            {
                publishedStates[handle] = state.Row;
            }
            RecordPending(handle, MaintenanceReason.ForcedChange, true, state);
            return WriteStatus.Queued;
        }

        /// <summary>实际重核后写入末坐标并清除旧计划。仅在封闭快照事务中合并两次暂存写。</summary>
        internal WriteStatus SetPositionAndInvalidateMotion(EntityHandle handle, Position position, int acceptedWriteCount)
        {
            if (!transactionMode)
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

        private WriteStatus WritePositionSnapshot(EntityHandle handle, Position position, int acceptedWriteCount,
            bool clearMotion, bool recordPending = true)
        {
            bool publish = transactionMode && !ReferenceEquals(publishedStates, stagedStates);
            StateRow state;
            {
                var dictionary = stagedStates.ordinary;
                int index = dictionary == null ? stagedStates.Find(handle) : -1;
                if (dictionary == null && index < 0)
                {
                    return WriteStatus.InvalidHandle;
                }
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
                ref StateRow row = ref (dictionary == null ? ref stagedStates.values[index]
                    : ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(dictionary, handle));
                if (Unsafe.IsNullRef(ref row))
                {
                    return WriteStatus.InvalidHandle;
                }
#else
                StateRow local = default;
                if (dictionary != null && !dictionary.TryGetValue(handle, out local))
                {
                    return WriteStatus.InvalidHandle;
                }
                ref StateRow row = ref (dictionary == null ? ref stagedStates.values[index] : ref local);
#endif
                if (acceptedWriteCount <= 0 || !IsFinite(position))
                {
                    return WriteStatus.InvalidInput;
                }

                // 先算完可能溢出的版本。失败前不修改槽，引用不跨字典操作。
                long nextVersion = row.PoseVersion + acceptedWriteCount;
                row.Position = position;
                row.PoseVersion = nextVersion;
                if (clearMotion)
                {
                    row.HasMotionPlan = false;
                    row.MotionPlan = default;
                }
#if !NET6_0_OR_GREATER || UNITY_5_3_OR_NEWER
                if (dictionary != null)
                {
                    dictionary[handle] = local;
                }
#endif
                if (!publish && !recordPending)
                {
                    return WriteStatus.Queued;
                }
                state = row;
            }
            if (publish)
            {
                publishedStates[handle] = state;
            }
            if (recordPending)
            {
                RecordPending(handle, clearMotion ? MaintenanceReason.ForcedChange : MaintenanceReason.Position, true, state.Snapshot());
            }
            return WriteStatus.Queued;
        }

#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
        // 同步封闭点流在真实几何维护期间不移动A03行，复用已验证完整句柄的行下标。
        internal WriteStatus WriteAndCommitCoveredSample(EntityHandle handle, int index, Position position, int acceptedWriteCount)
        {
            if (transactionMode && stagedStates.ordinary == null && ReferenceEquals(publishedStates, stagedStates)
                && pending.Count == 0 && pendingIndex.Count == 0 && pending.Capacity > 0 && pendingIndex.EnsureCapacity(0) > 0
                && stagedStates.ExactRow(index, handle))
            {
                if (acceptedWriteCount <= 0 || !IsFinite(position)) return WriteStatus.InvalidInput;
                ref StateRow row = ref stagedStates.values[index];
                long nextVersion = row.PoseVersion + acceptedWriteCount;
                row.Position = position;
                row.PoseVersion = nextVersion;
                if (row.HasMotionPlan) { row.HasMotionPlan = false; row.MotionPlan = default; }
                return WriteStatus.Queued;
            }
            return WriteAndCommitSample(handle, position, acceptedWriteCount, keepMotion: false, hasWorkingSnapshot: true);
        }
#endif

        /// <summary>普通采样成功后局部提交。封闭准备期的两个维护容器均已预热且为空时，省去登记和空提交。</summary>
        internal WriteStatus WriteAndCommitSample(EntityHandle handle, Position position, int acceptedWriteCount,
            bool keepMotion, bool hasWorkingSnapshot)
        {
            WriteStatus status;
            // 封闭事务中两个写入口都只写一次快照。空且已预热时，在传递整份快照给维护队列前跳过登记。
            if (hasWorkingSnapshot && transactionMode
                && pending.Count == 0 && pendingIndex.Count == 0 && pending.Capacity > 0 && pendingIndex.EnsureCapacity(0) > 0)
            {
                // 仅封闭点流共用同一张表。保留完整柄查找与输入校验，不创建普通字典所需的整行临时值。
                if (stagedStates.ordinary == null && ReferenceEquals(publishedStates, stagedStates))
                {
                    int index = stagedStates.Find(handle);
                    if (index < 0) return WriteStatus.InvalidHandle;
                    if (acceptedWriteCount <= 0 || !IsFinite(position)) return WriteStatus.InvalidInput;
                    ref StateRow row = ref stagedStates.values[index];
                    long nextVersion = row.PoseVersion + acceptedWriteCount;
                    row.Position = position;
                    row.PoseVersion = nextVersion;
                    // 创建和清除计划都成对写入 false/default。
                    if (!keepMotion && row.HasMotionPlan)
                    {
                        row.HasMotionPlan = false;
                        row.MotionPlan = default;
                    }
                    return WriteStatus.Queued;
                }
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

        // PointFirst shares one store. Other closed hosts write both stores inline. Direct standalone callers
        // still stage until Commit and discard unpublished changes via AbortPending.
        public void Commit()
        {
            if (!transactionMode)
            {
                handles.Commit();
                foreach (PendingMaintenance item in pending)
                {
                    if (stagedStates.TryGetValue(item.Entity, out StateRow state))
                        publishedStates[item.Entity] = state;
                    else
                        publishedStates.Remove(item.Entity);
                }
            }
            ClearPending();
        }

        public void AbortPending()
        {
            if (!transactionMode)
            {
                foreach (PendingMaintenance item in pending)
                {
                    if (publishedStates.TryGetValue(item.Entity, out StateRow state))
                        stagedStates[item.Entity] = state;
                    else
                        stagedStates.Remove(item.Entity);
                }
            }
            handles.AbortPending();
            ClearPending();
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

        /// <summary>独立调用仍用原字典。仅空的封闭点流把发布与工作绑定到同一份连续行。</summary>
        private sealed class StateTable
        {
            private readonly WorldSession owner;
            private EntityHandle[] keys = Array.Empty<EntityHandle>();
            private int[] slots = Array.Empty<int>();
            private Dictionary<EntityHandle, int>? spill;
            private int used;
            private int firstCapacity;

            internal Dictionary<EntityHandle, StateRow>? ordinary = new Dictionary<EntityHandle, StateRow>();
            internal StateRow[] values = Array.Empty<StateRow>();
            internal int Count => ordinary?.Count ?? used;

            internal StateTable(WorldSession owner)
            {
                this.owner = owner;
            }

            /// <summary>容量是已有构造参数给出的提示。扩容不改变行号或例外键的原归属。</summary>
            internal void UseClosed(int capacity)
            {
                // 宿主已安装兴趣分区。分配留到首次实际行写入，避免启用中途失败。
                firstCapacity = capacity;
                ordinary = null;
            }

            private void Grow(int capacity)
            {
                var newSlots = new int[capacity];
                var newKeys = new EntityHandle[capacity];
                var newValues = new StateRow[capacity];
                Array.Copy(slots, newSlots, slots.Length);
                Array.Copy(keys, newKeys, used);
                Array.Copy(values, newValues, used);
                slots = newSlots;
                keys = newKeys;
                values = newValues;
            }

            /// <summary>仅限当前操作使用。直索保存行号加一，空槽或其他代仍须查例外表。</summary>
            internal bool ExactRow(int index, EntityHandle handle) => (uint)index < (uint)used && keys[index] == handle;

            internal int Find(EntityHandle handle)
            {
                if (handle.Slot < 0 || handle.Generation <= 0 || handle.Owner != owner)
                {
                    return -1;
                }
                if (handle.Slot < slots.Length)
                {
                    int marker = slots[handle.Slot];
                    if (marker < 0 || marker > used)
                    {
                        throw new InvalidOperationException("Invalid movement slot.");
                    }
                    if (marker != 0)
                    {
                        EntityHandle installed = keys[marker - 1];
                        if (installed == handle)
                        {
                            return marker - 1;
                        }
                        if (installed.Slot != handle.Slot || installed.Owner != owner || installed.Generation <= 0)
                        {
                            throw new InvalidOperationException("Invalid movement identity.");
                        }
                    }
                }
                if (spill == null || spill.Count == 0 || !spill.TryGetValue(handle, out int index))
                {
                    return -1;
                }
                if (index < 0 || index >= used || keys[index] != handle)
                {
                    throw new InvalidOperationException("Invalid movement exception index.");
                }
                return index;
            }

            internal bool ContainsKey(EntityHandle handle)
            {
                return ordinary != null ? ordinary.ContainsKey(handle) : Find(handle) >= 0;
            }

            internal bool TryGetValue(EntityHandle handle, out StateRow value)
            {
                if (ordinary != null)
                {
                    return ordinary.TryGetValue(handle, out value);
                }
                int index = Find(handle);
                value = index >= 0 ? values[index] : default;
                return index >= 0;
            }

            internal StateRow this[EntityHandle handle]
            {
                get
                {
                    return TryGetValue(handle, out StateRow value) ? value : throw new KeyNotFoundException();
                }
                set
                {
                    if (ordinary != null)
                    {
                        ordinary[handle] = value;
                        return;
                    }
                    int index = Find(handle);
                    if (index >= 0)
                    {
                        values[index] = value;
                        return;
                    }
                    Append(handle, in value);
                }
            }

            /// <summary>先备齐可能扩容的容器，再安装完整身份与状态。高槽不参与容量计算。</summary>
            private void Append(EntityHandle handle, in StateRow value)
            {
                if (handle.Slot < 0 || handle.Generation <= 0 || handle.Owner != owner)
                {
                    throw new InvalidOperationException("Invalid movement key.");
                }
                int next = checked(used + 1);
                int capacity = values.Length;
                if (used == capacity)
                {
                    capacity = used == 0 && firstCapacity > 0
                        ? firstCapacity
                        : (int)Math.Min(int.MaxValue, Math.Max(4L, 2L * used));
                }
                bool direct = handle.Slot < capacity && (handle.Slot >= slots.Length || slots[handle.Slot] == 0);
                if (!direct)
                {
                    spill ??= new Dictionary<EntityHandle, int>();
                    spill.EnsureCapacity(checked(spill.Count + 1));
                }
                if (capacity > values.Length)
                {
                    Grow(capacity);
                }
                if (direct)
                {
                    slots[handle.Slot] = next;
                }
                else
                {
                    spill!.Add(handle, used);
                }
                keys[used] = handle;
                values[used] = value;
                used = next;
            }

            /// <summary>删除与换尾均需确认旧行恰有一个索引指向它。</summary>
            private bool IsDirect(EntityHandle handle, int index)
            {
                if (index < 0 || index >= used || keys[index] != handle ||
                    handle.Slot < 0 || handle.Generation <= 0 || handle.Owner != owner)
                {
                    throw new InvalidOperationException("Invalid movement row.");
                }
                bool direct = handle.Slot < slots.Length && slots[handle.Slot] == index + 1;
                int offset = -1;
                bool extra = spill != null && spill.TryGetValue(handle, out offset);
                if (direct == extra || (extra && offset != index))
                {
                    throw new InvalidOperationException("Invalid movement row ownership.");
                }
                return direct;
            }

            internal void Remove(EntityHandle handle)
            {
                if (ordinary != null)
                {
                    ordinary.Remove(handle);
                    return;
                }
                int index = Find(handle);
                if (index < 0)
                {
                    return;
                }
                int tail = used - 1;
                EntityHandle moving = keys[tail];
                bool direct = IsDirect(handle, index);
                bool moveDirect = index != tail && IsDirect(moving, tail);
                if (direct)
                {
                    slots[handle.Slot] = 0;
                }
                else if (!spill!.Remove(handle))
                {
                    throw new InvalidOperationException("Missing movement exception.");
                }
                if (index != tail)
                {
                    if (moveDirect)
                    {
                        slots[moving.Slot] = index + 1;
                    }
                    else
                    {
                        spill![moving] = index;
                    }
                    keys[index] = moving;
                    values[index] = values[tail];
                }
                keys[tail] = default;
                values[tail] = default;
                used = tail;
            }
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
