using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>补充场景的公开世界驱动器：只用 PublicAoiWorld 公共入口与只读查询，不访问产品内部。</summary>
internal sealed class ProbeWorld : IDisposable
{
    /// <summary>以严格匹配的 FishMMO provider 构造公开世界；其他 providerName（含已退役的 Reference）在构造前抛出 ArgumentOutOfRangeException。</summary>
    public ProbeWorld(WorldSession owner, string providerName, DeadlineHostOptions options)
    {
        if (!string.Equals(providerName, "FishMMO", StringComparison.Ordinal))
        {
            throw new ArgumentOutOfRangeException(nameof(providerName), providerName, "only exact FishMMO provider is supported");
        }

        World = new PublicAoiWorld(owner, DeadlineProviderKind.FishMMO, options, 32);
    }

    public PublicAoiWorld World { get; }

    public void Dispose()
    {
        World.Dispose();
    }

    public EntityHandle Create(long businessId, Position position, ShapeConfig shape)
    {
        EntityHandle handle = World.Create(businessId, position, shape);
        Suite.True(handle != default(EntityHandle), "PROBE.CREATE", "create rejected for business " + businessId);
        Suite.True(!World.TryGetPublishedEntity(handle, out _), "PROBE.CREATE.PENDING", "reserved handle is absent from committed snapshots");
        return handle;
    }

    public TickStatus Step(long tick)
    {
        return World.Tick(tick);
    }

    public HostEntitySnapshot Snapshot(EntityHandle handle)
    {
        Suite.True(World.TryGetPublishedEntity(handle, out HostEntitySnapshot snapshot), "PROBE.SNAPSHOT", "entity not published");
        return snapshot;
    }

    public EntityAppointment Appointment(EntityHandle handle)
    {
        Suite.True(World.TryGetAppointment(handle, out EntityAppointment appointment), "PROBE.APPT", "appointment missing");
        return appointment;
    }

    public bool HasAppointment(EntityHandle handle)
    {
        return World.TryGetAppointment(handle, out _);
    }

    public HashSet<string> Cells(HostEntitySnapshot snapshot)
    {
        HashSet<string> cells = new HashSet<string>();
        for (int index = 0; index < snapshot.RegisteredCells.Length; index++)
        {
            CellKey cell = snapshot.RegisteredCells[index];
            cells.Add(cell.Layer.ToString() + ":" + cell.X.ToString() + ":" + cell.Z.ToString());
        }

        return cells;
    }

    public HashSet<EntityHandle> BucketMembers(int x, int z)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount read = World.ReadPublishedCell(new CellKey(IndexLayer.Coarse, x, z), buffer);
        Suite.True(read.Status == ReadStatus.Complete, "PROBE.BUCKET", "bucket read status " + read.Status);
        HashSet<EntityHandle> members = new HashSet<EntityHandle>();
        for (int index = 0; index < read.Written; index++)
        {
            members.Add(buffer[index]);
        }

        return members;
    }
}
