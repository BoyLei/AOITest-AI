using System;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Contracts
{
    /// <summary>
    /// 独立的静态实体只读查询与批量区带差量契约。
    /// 由完整宿主统一公开，所有读取仅针对最后成功发布的世界版本。
    /// </summary>
    public interface IAoiStaticQueries
    {
        /// <summary>
        /// 查找已提交的当前场景实体身份；未找到时返回 false，输出默认无效标识。
        /// </summary>
        bool TryFindStatic(long sceneId, long localId, out StaticKey key);

        /// <summary>
        /// 读取观察者的静态实体粗状态；有效实体未被关注为 Hidden，
        /// 无效观察者、错误世界会话或旧实体身份为 NotFound。
        /// </summary>
        Zone GetStaticState(ObserverHandle observer, StaticKey key);

        /// <summary>
        /// 将可见静态实体身份复制到调用者缓冲区，返回所需数量、写入数量及公共发布版本。
        /// 缓冲不足时不写入；无效观察者返回 InvalidObserver，数量均为零。
        /// </summary>
        ReadCount GetStaticVisible(ObserverHandle observer, Span<StaticKey> destination);

        /// <summary>
        /// 将预载且不可见的静态实体身份复制到调用者缓冲区，返回所需数量、写入数量及公共发布版本。
        /// 缓冲不足时不写入；无效观察者返回 InvalidObserver，数量均为零。
        /// </summary>
        ReadCount GetStaticPreload(ObserverHandle observer, Span<StaticKey> destination);

        /// <summary>
        /// 成功统一提交后，按观察者发布静态净区带差量；此流与动态事件共用同一公共发布版本。
        /// </summary>
        event StaticZoneBatch? StaticChanged;
    }
}
