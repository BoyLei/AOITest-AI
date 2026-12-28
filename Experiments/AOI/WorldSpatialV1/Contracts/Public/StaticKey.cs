using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.StaticIndex
{
    /// <summary>
    /// 静态实体的稳定值身份，只用于所属世界会话内的场景记录。
    /// 默认值是无效标识：世界 ID、会话 ID 和场景世代都必须为正，场景 ID 与局部实体 ID 可为零或负数。
    /// 形式合法的身份不代表当前记录仍存活，卸载和重新导入后须以当前已提交索引验证完整身份。
    /// </summary>
    /// <param name="Owner">所属世界及会话，分别参与完整值比较。</param>
    /// <param name="SceneId">该世界内场景数据包的标识。</param>
    /// <param name="LocalId">该场景包内静态实体的原始局部标识，不是数组下标。</param>
    /// <param name="SceneEpoch">该场景包本次有效导入的正世代，重新导入时区分新旧生命周期。</param>
    public readonly record struct StaticKey(WorldSession Owner, long SceneId, long LocalId, long SceneEpoch);
}
