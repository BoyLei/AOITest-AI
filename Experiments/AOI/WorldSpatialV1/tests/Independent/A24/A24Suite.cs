using WorldSpatial.V1.Deadline;

namespace Independent.A24;

/// <summary>A24 独立套件入口：按真实 provider 运行静态、身份、几何、观察者、通知、精判与回退用例。</summary>
internal static partial class PublicFacadeSuite
{
    public static void Run(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        TestStaticScene(provider, prefix, log);
        TestIdentityAndDenseRows(provider, prefix, log);
        TestOrientationShapeInvalidation(provider, prefix, log);
        TestObserverLifecycleAndReads(provider, prefix, log);
        TestNotificationsAndReentrancy(provider, prefix, log);
        TestPrecisionLayerAlignment(provider, prefix, log);
        TestExplicitFallback(provider, prefix, log);
        TestFix1CallbackLayerGuard(provider, prefix, log);
        TestFix1CallbackQueuedWrites(provider, prefix, log);
        TestFix1SameTickVersionOrder(provider, prefix, log);
        TestFix1StagedCreate(provider, prefix, log);
        TestFix1DisposeDeferred(provider, prefix, log);
    }
}
