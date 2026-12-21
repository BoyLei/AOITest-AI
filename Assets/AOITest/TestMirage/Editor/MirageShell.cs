using System;
using System.Collections.Generic;

namespace Mirage.Logging
{
    /// <summary>
    /// 为 Mirage 独立验证提供日志工厂替身。
    /// </summary>
    public static class LogFactory
    {
        public static UnityEngine.ILogger GetLogger(Type _) => null;
    }
}

namespace Mirage
{
    /// <summary>
    /// 提供 Mirage 测试场景所需的最小事件接口替身。
    /// </summary>
    public class Event
    {
        public void AddListener(Action a)
        {
        }
    }

    /// <summary>
    /// 为 Mirage 可见性测试提供身份对象及 Transform。
    /// </summary>
    public class NetworkIdentity
    {
        public UnityEngine.Transform transform = MirageAoiProbe.NewTransform();
        public Event OnStartServer = new(), OnStopServer = new();
        public void RebuildObservers(bool b)
        {
        }
    }

    /// <summary>
    /// 定义 Mirage 独立测试所需的玩家替身契约。
    /// </summary>
    public interface INetworkPlayer
    {
        NetworkIdentity Identity { get; }

        bool HasCharacter { get; }
    }

    /// <summary>
    /// 提供可切换角色状态的测试玩家。
    /// </summary>
    public class TestPlayer : INetworkPlayer
    {
        public NetworkIdentity Identity { get; } = new();
        public bool HasCharacter { get; set; } = true;
    }

    /// <summary>
    /// 提供测试使用的已认证玩家列表。
    /// </summary>
    public class FakeServer
    {
        public List<INetworkPlayer> AuthenticatedPlayers = new();
    }

    /// <summary>
    /// 为 Mirage 原始可见性规则提供最小基类替身。
    /// </summary>
    public abstract class NetworkVisibility
    {
        public NetworkIdentity Identity = new();
        public UnityEngine.Transform transform => Identity.transform;

        public FakeServer Server = new();
        public abstract bool OnCheckObserver(INetworkPlayer p);
        public abstract void OnRebuildObservers(HashSet<INetworkPlayer> observers, bool initialize);
        public void InvokeRepeating(string n, float start, float interval)
        {
        }

        public void CancelInvoke(string n)
        {
        }
    }
}
