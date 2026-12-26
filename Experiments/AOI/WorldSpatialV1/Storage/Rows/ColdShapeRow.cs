using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Storage.Rows;

/// <summary>冷区单个实体的体型只读结果；有效形状变化时版本递增，不随密集热行尾交换移动或复制。</summary>
public readonly record struct ColdShapeRow
{
    /// <summary>实体的稳定身份，尾交换不改变其值。</summary>
    public EntityHandle Handle { get; init; }

    /// <summary>创建或最近一次有效尺寸变更时登记的体型配置。</summary>
    public ShapeConfig Shape { get; init; }

    /// <summary>该实体冷体型的版本；有效形状变化时递增。</summary>
    public long ShapeVersion { get; init; }

    /// <summary>按稳定身份、体型配置与形状版本创建只读冷行。</summary>
    public ColdShapeRow(EntityHandle handle, ShapeConfig shape, long shapeVersion)
    {
        Handle = handle;
        Shape = shape;
        ShapeVersion = shapeVersion;
    }

    /// <summary>解构为稳定身份、体型配置与形状版本，保持值语义与 with 兼容。</summary>
    public void Deconstruct(out EntityHandle handle, out ShapeConfig shape, out long shapeVersion)
    {
        handle = Handle;
        shape = Shape;
        shapeVersion = ShapeVersion;
    }
}
