using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

namespace WorldSpatial.V1.Integration.StaticIngress
{
    /// <summary>
    /// 将静态包烘焙网格的匹配依据绑定到同一配置创建的真实公共世界。
    /// 只允许自身创建世界，不提供绑定既有世界和独立格宽的入口。
    /// </summary>
    public sealed class StaticHostContext
    {
        private StaticHostContext(WorldSession owner, DeadlineHostOptions hostOptions)
        {
            World = new PublicAoiWorld(owner, DeadlineProviderKind.FishMMO, hostOptions);
            Owner = World.Owner;
            CellWidth = hostOptions.CellWidth;
            Importer = new CheckedStaticSceneImporter(this);
        }

        /// <summary>由本上下文创建的真实世界；调用方负责该世界的使用和释放。</summary>
        public PublicAoiWorld World { get; }

        /// <summary>从真实世界取得并冻结的世界会话。</summary>
        public WorldSession Owner { get; }

        /// <summary>与真实宿主构造使用同一配置的粗格宽度。</summary>
        public double CellWidth { get; }

        /// <summary>只使用本上下文创建的真实世界，不允许重新配对外部世界。</summary>
        public CheckedStaticSceneImporter Importer { get; }

        /// <summary>
        /// 使用调用方明确提供的宿主配置创建 FishMMO 公共世界。
        /// 格宽必须为正有限数；其他宿主参数由真实世界构造负责校验。
        /// </summary>
        public static StaticHostContext Create(WorldSession owner, DeadlineHostOptions hostOptions)
        {
            ArgumentNullException.ThrowIfNull(hostOptions);
            if (!double.IsFinite(hostOptions.CellWidth) || hostOptions.CellWidth <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(hostOptions));
            }

            return new StaticHostContext(owner, hostOptions);
        }
    }
}
