using System;
using AOITest.Research.Deadlines;

namespace WorldSpatial.V1.Deadline;

/// <summary>
/// 仅由支持显式预留的真实调度后端实现的内部能力。构造容量是预留提示，
/// 不要求原生自动增长的后端实现此接口，也不改变 M1 的公开预约接口。
/// </summary>
internal interface IDeadlineCapacityReservation
{
    /// <summary>已实际保留的预约槽容量。</summary>
    int ReservedCapacity { get; }

    /// <summary>保证至少所需容量；预留操作不得改变有效票据或时钟。</summary>
    void ReserveCapacity(int requiredCapacity);
}

/// <summary>选择真实调度后端并创建 M1 合同接口；返回实例按单写者、单世界/会话使用，不自启线程或时钟。</summary>
public static class DeadlineProviders
{
    /// <summary>FishMMO 适配后端标识，用于装配与逐臂记录。</summary>
    public const string FishMMOProviderId = "fishmmo-timerwheel-1155a0dee2f9";

    /// <summary>复用的 FishMMO TimerWheel 上游提交。</summary>
    public const string FishMMOUpstreamCommit = "1155a0dee2f99be82fb358628c88f1bb4c280577";

    /// <summary>复用的 FishMMO TimerWheel 上游文件 blob。</summary>
    public const string FishMMOSourceBlob = "a263d0aab5125448b72984ec1b4de9f0d4251091";

    /// <summary>
    /// Fish 适配器的实际可表示容量上界，同时满足数组上限、堆子索引 index * 2 + 1，
    /// 以及上游扩容时旧容量翻倍的整型范围。这不是 AOI 业务实体数量上限。
    /// </summary>
    internal static int MaximumSafeCapacity => Math.Min(PortableCapacity.MaxArrayLength, (int.MaxValue / 2) + 1);

    /// <summary>
    /// 计算打包数组的安全预留目标，不分配内存、不改变票据；已足够时保持当前容量。
    /// 需要增长时在可表示范围内按需求和翻倍值取较大者，绝不截断实际需求。
    /// </summary>
    internal static int GetCapacityTarget(int currentCapacity, int requiredCapacity)
    {
        int maximum = MaximumSafeCapacity;
        if (currentCapacity <= 0 || currentCapacity > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(currentCapacity));
        }
        if (requiredCapacity < 0 || requiredCapacity > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(requiredCapacity));
        }
        if (requiredCapacity <= currentCapacity)
        {
            return currentCapacity;
        }

        long doubled = checked((long)currentCapacity * 2);
        long target = Math.Max((long)requiredCapacity, Math.Min(doubled, maximum));
        return checked((int)target);
    }

    /// <summary>
    /// 仅请求真实后端已经提供的可选预留能力。返回 false 仅代表后端没有显式预留接口，
    /// 不代表预约失败；调用方仍走同一个调度器的标准接口。
    /// </summary>
    internal static bool TryReserveCapacity(IAoiDeadlineScheduler scheduler, int requiredCapacity)
    {
        if (scheduler is null) throw new ArgumentNullException(nameof(scheduler));
        if (requiredCapacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requiredCapacity));
        }
        if (scheduler is not IDeadlineCapacityReservation reservation)
        {
            return false;
        }

        if (reservation.ReservedCapacity < requiredCapacity)
        {
            reservation.ReserveCapacity(requiredCapacity);
            if (reservation.ReservedCapacity < requiredCapacity)
            {
                throw new InvalidOperationException("The deadline provider did not reserve the requested capacity.");
            }
        }

        return true;
    }

    /// <summary>返回指定后端的稳定标识；未知枚举值抛 ArgumentOutOfRangeException。</summary>
    /// <param name="provider">已接入的真实第三方后端；旧编号0已退休。</param>
    public static string GetProviderId(DeadlineProviderKind provider)
    {
        if (provider != DeadlineProviderKind.FishMMO)
        {
            throw new ArgumentOutOfRangeException(nameof(provider));
        }

        return FishMMOProviderId;
    }

    /// <summary>按后端种类创建 M1 调度器；capacity 为初始容量预留提示，startTick 为初始绝对时刻。</summary>
    /// <param name="provider">当前仅支持真实 FishMMO 后端。</param>
    /// <param name="capacity">独立 OwnerKey 的初始预约槽预留量，必须大于零。</param>
    /// <param name="startTick">初始非负绝对时刻；构造后仍可预约该时刻之后的未来时刻。</param>
    /// <param name="fishSpokes">Fish 轮槽数，仅 FishMMO 使用并向上取整为 2 的幂。</param>
    public static IAoiDeadlineScheduler Create(DeadlineProviderKind provider, int capacity, long startTick = 0, int fishSpokes = 256)
    {
        if (provider != DeadlineProviderKind.FishMMO)
        {
            throw new ArgumentOutOfRangeException(nameof(provider));
        }

        return CreateFishMMO(capacity, startTick, fishSpokes);
    }

    /// <summary>创建 FishMMO TimerWheel 适配实例；对外只暴露 M1 合同与带票到期序列。</summary>
    public static IAoiDeadlineScheduler CreateFishMMO(int capacity, long startTick = 0, int spokes = 256)
    {
        return new FishMMODeadlineScheduler(capacity, startTick, spokes);
    }
}
