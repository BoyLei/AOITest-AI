using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Storage.Rows;

/// <summary>热区单个实体的只读查找视图：稳定身份及当前连续行下标，不携带可写坐标副本。</summary>
public readonly record struct HotRow
{
    /// <summary>实体的稳定身份，尾交换不改变其值。</summary>
    public EntityHandle Handle { get; init; }

    /// <summary>当前密集热行下标，只在当前读取版本内有效。</summary>
    public int DenseIndex { get; init; }

    /// <summary>按稳定身份与当前密集下标创建只读热行。</summary>
    public HotRow(EntityHandle handle, int denseIndex)
    {
        Handle = handle;
        DenseIndex = denseIndex;
    }

    /// <summary>解构为稳定身份与当前密集下标，保持与位置记录一致的值语义。</summary>
    public void Deconstruct(out EntityHandle handle, out int denseIndex)
    {
        handle = Handle;
        denseIndex = DenseIndex;
    }
}
