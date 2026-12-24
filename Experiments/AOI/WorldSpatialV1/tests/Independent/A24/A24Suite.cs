using WorldSpatial.V1.Deadline;

namespace Independent.A24;

/// <summary>A24 独立套件入口：按真实 provider 运行静态、身份、几何、观察者、通知、精判与回退用例。</summary>
internal static partial class PublicFacadeSuite
{
    /// <summary>独立分块定位；无选择参数时仍运行完整套件，不把单块绿误报作整套通过。</summary>
    public static void RunBlock(string name, DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        switch (name)
        {
            case "entity":
                TestIdentityAndDenseRows(provider, prefix, log);
                break;
            case "static":
                TestStaticScene(provider, prefix, log);
                break;
            case "observer":
                TestObserverLifecycleAndReads(provider, prefix, log);
                break;
            case "geometry":
                TestOrientationShapeInvalidation(provider, prefix, log);
                TestPrecisionLayerAlignment(provider, prefix, log);
                TestExplicitFallback(provider, prefix, log);
                break;
            case "atomic":
                TestBatchFailureAtomicity(provider, prefix, log);
                break;
            case "callback":
                TestNotificationsAndReentrancy(provider, prefix, log);
                break;
            case "staged":
                TestFix1CallbackLayerGuard(provider, prefix, log);
                TestFix1CallbackQueuedWrites(provider, prefix, log);
                TestFix1SameTickVersionOrder(provider, prefix, log);
                TestFix1StagedCreate(provider, prefix, log);
                TestFix1DisposeDeferred(provider, prefix, log);
                break;
            default:
                throw new System.ArgumentException("未知 A24 分块：" + name);
        }
    }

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
        TestBatchFailureAtomicity(provider, prefix, log);
    }
}
