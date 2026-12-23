using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Storage.Rows;

/// <summary>热区单个实体的只读查找视图：稳定身份及当前连续行下标，不携带可写坐标副本。</summary>
public readonly record struct HotRow(EntityHandle Handle, int DenseIndex);
