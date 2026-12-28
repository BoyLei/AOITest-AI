using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Publication;

/// <summary>格成员读写边界；发布层仅对工作副本调用写方法，对已提交副本只调用读方法。</summary>
public interface ICellMembershipStore
{
    void Add(CellKey cell, EntityHandle entity);

    void Remove(CellKey cell, EntityHandle entity);

    bool Contains(CellKey cell, EntityHandle entity);

    int Count(CellKey cell);

    int CopyMembers(CellKey cell, Span<EntityHandle> destination);
}
