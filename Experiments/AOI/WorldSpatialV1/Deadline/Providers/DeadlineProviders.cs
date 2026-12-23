using System;
using AOITest.Research.Deadlines;

namespace WorldSpatial.V1.Deadline;

/// <summary>选择真实调度后端并创建 M1 合同接口；返回实例按单写者、单世界/会话使用，不自启线程或时钟。</summary>
public static class DeadlineProviders
{
    /// <summary>参考后端标识，用于装配与逐臂记录。</summary>
    public const string ReferenceProviderId = "reference-deadline-m1";

    /// <summary>FishMMO 适配后端标识，用于装配与逐臂记录。</summary>
    public const string FishMMOProviderId = "fishmmo-timerwheel-1155a0dee2f9";

    /// <summary>复用的 FishMMO TimerWheel 上游提交。</summary>
    public const string FishMMOUpstreamCommit = "1155a0dee2f99be82fb358628c88f1bb4c280577";

    /// <summary>复用的 FishMMO TimerWheel 上游文件 blob。</summary>
    public const string FishMMOSourceBlob = "a263d0aab5125448b72984ec1b4de9f0d4251091";

    /// <summary>返回指定后端的稳定标识；未知枚举值抛 ArgumentOutOfRangeException。</summary>
    /// <param name="provider">已冻结的两种真实后端之一。</param>
    public static string GetProviderId(DeadlineProviderKind provider)
    {
        switch (provider)
        {
            case DeadlineProviderKind.Reference:
                return ReferenceProviderId;
            case DeadlineProviderKind.FishMMO:
                return FishMMOProviderId;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider));
        }
    }

    /// <summary>按后端种类创建 M1 调度器；capacity 为未完成预约上限，startTick 为初始绝对时刻。</summary>
    /// <param name="provider">参考或 FishMMO 后端。</param>
    /// <param name="capacity">同时未完成的独立 OwnerKey 上限，必须大于零。</param>
    /// <param name="startTick">初始非负绝对时刻；构造后仍可预约该时刻之后的未来时刻。</param>
    /// <param name="fishSpokes">Fish 轮槽数，仅 FishMMO 使用并向上取整为 2 的幂。</param>
    public static IAoiDeadlineScheduler Create(DeadlineProviderKind provider, int capacity, long startTick = 0, int fishSpokes = 256)
    {
        switch (provider)
        {
            case DeadlineProviderKind.Reference:
                return CreateReference(capacity, startTick);
            case DeadlineProviderKind.FishMMO:
                return CreateFishMMO(capacity, startTick, fishSpokes);
            default:
                throw new ArgumentOutOfRangeException(nameof(provider));
        }
    }

    /// <summary>创建 M1 参考后端实例；与旧 M1 合同及参考实现保持同一行为与票据语义。</summary>
    public static IAoiDeadlineScheduler CreateReference(int capacity, long startTick = 0)
    {
        return new ReferenceDeadlineScheduler(capacity, startTick);
    }

    /// <summary>创建 FishMMO TimerWheel 适配实例；对外只暴露 M1 合同与带票到期序列。</summary>
    public static IAoiDeadlineScheduler CreateFishMMO(int capacity, long startTick = 0, int spokes = 256)
    {
        return new FishMMODeadlineScheduler(capacity, startTick, spokes);
    }
}
