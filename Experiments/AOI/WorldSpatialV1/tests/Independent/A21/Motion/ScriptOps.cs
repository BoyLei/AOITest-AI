using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>只构造固定输入操作的小型工厂，不访问任何产品状态。</summary>
internal static class ScriptOps
{
    public static ModelOp Register(string observerKey, ViewSpec view)
    {
        return new ModelOp { Kind = "RegisterObserver", ObserverKey = observerKey, View = view };
    }

    public static ModelOp Create(string key, Position position, ShapeConfig shape)
    {
        return new ModelOp { Kind = "Create", Key = key, Position = position, Shape = shape };
    }

    public static ModelOp SetPosition(string key, Position position)
    {
        return new ModelOp { Kind = "SetPosition", Key = key, Position = position };
    }

    public static ModelOp SetMotion(string key, MotionPlan plan)
    {
        return new ModelOp { Kind = "SetMotion", Key = key, Plan = plan };
    }

    public static ModelOp SetOrientation(string key, Rotation orientation)
    {
        return new ModelOp { Kind = "SetOrientation", Key = key, Orientation = orientation };
    }

    public static ModelOp SetShape(string key, ShapeConfig shape)
    {
        return new ModelOp { Kind = "SetShape", Key = key, Shape = shape };
    }

    public static ModelOp InvalidateMotion(string key)
    {
        return new ModelOp { Kind = "InvalidateMotion", Key = key };
    }

    public static ModelOp Remove(string key)
    {
        return new ModelOp { Kind = "Remove", Key = key };
    }

    public static ModelOp UpdateLayerCoverage(string key, params BakedCell[] cells)
    {
        return new ModelOp { Kind = "UpdateLayerCoverage", Key = key, Cells = cells };
    }

    public static ModelOp StageSetPosition(string key, Position position)
    {
        return new ModelOp { Kind = "StageSetPosition", Key = key, Position = position };
    }

    public static ModelOp StageObserverUpdate(string observerKey, ViewSpec view)
    {
        return new ModelOp { Kind = "StageObserverUpdate", ObserverKey = observerKey, View = view };
    }

    public static ModelOp CommitPending()
    {
        return new ModelOp { Kind = "CommitPending" };
    }

    public static ModelOp AbortPending()
    {
        return new ModelOp { Kind = "AbortPending" };
    }

    public static ModelOp FallbackToReference()
    {
        return new ModelOp { Kind = "FallbackToReference" };
    }
}
