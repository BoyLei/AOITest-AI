using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Integration.StaticIngress;

/// <summary>旧包没有元数据时，显式由生产方承诺相同世界网格及真实原形；默认值不是保证。</summary>
public readonly record struct LegacyBakeGuarantee(StaticBakeManifest ProducerManifest, bool ProducerGuaranteesGridAndExactGeometry);

/// <summary>
/// 静态包受理前校验烘焙清单。唯一构造来自绑定实际Fish世界的上下文；
/// 不修改原IStaticSceneData及raw ImportStatic，也不接受替换的world、宽度或隐式猜测。
/// </summary>
public sealed class CheckedStaticSceneImporter
{
    private readonly StaticHostContext context;

    internal CheckedStaticSceneImporter(StaticHostContext context)
    {
        this.context = context;
    }

    /// <summary>只有本世界精确匹配的显式静态烘焙清单才转真实原始受理；保留其原始返回与异常。</summary>
    public WriteStatus Import(IStaticSceneData package, StaticBakeManifest manifest)
    {
        if (package is null || !MatchesWorld(manifest))
        {
            return WriteStatus.InvalidInput;
        }

        return context.World.ImportStatic(package);
    }

    /// <summary>无原元数据的旧包需要明确保证，且其保证内容同样匹配绑定世界；无保证不读取包。</summary>
    public WriteStatus ImportLegacyTrusted(IStaticSceneData package, LegacyBakeGuarantee guarantee)
    {
        if (!guarantee.ProducerGuaranteesGridAndExactGeometry)
        {
            return WriteStatus.InvalidInput;
        }

        return Import(package, guarantee.ProducerManifest);
    }

    private bool MatchesWorld(StaticBakeManifest manifest) =>
        manifest.IsValid && manifest.CellWidth == context.CellWidth;
}
