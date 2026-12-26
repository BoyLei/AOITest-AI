using System;
using System.Collections.Generic;

namespace FishNet.Object
{
    /// <summary>
    /// 为距离条件测试提供带 Transform 的网络对象替身。
    /// </summary>
    public class NetworkObject
    {
        public UnityEngine.Transform transform = FishNetAoiProbe.NewTransform();
    }
}

namespace FishNet.Connection
{
    /// <summary>
    /// 为距离条件测试提供连接所属对象集合。
    /// </summary>
    public class NetworkConnection
    {
        public HashSet<FishNet.Object.NetworkObject> Objects = new();
    }
}

namespace FishNet.Observing
{
    /// <summary>
    /// 用于独立 FishNet 测试的条件类型。
    /// </summary>
    public enum ObserverConditionType
    {
        Timed
    }

    /// <summary>
    /// 为 FishNet 原始条件代码提供最小测试契约。
    /// </summary>
    public abstract class ObserverCondition
    {
        public FishNet.Object.NetworkObject NetworkObject;
        public abstract bool ConditionMet(FishNet.Connection.NetworkConnection connection, bool currentlyAdded, out bool notProcessed);
        public abstract ObserverConditionType GetConditionType();
    }
}
