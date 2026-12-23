using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Storage.Rows;

/// <summary>冷区单个实体的体型只读结果；有效形状变化时版本递增，不随密集热行尾交换移动或复制。</summary>
public readonly record struct ColdShapeRow(EntityHandle Handle, ShapeConfig Shape, long ShapeVersion);
