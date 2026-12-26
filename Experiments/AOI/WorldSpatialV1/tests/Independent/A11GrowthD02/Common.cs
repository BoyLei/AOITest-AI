using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;

namespace Independent.A11GrowthD02;

/// <summary>共享真实断言、类型与装配审计；不构造测试替身。</summary>
internal static class Check
{
    private static int checks;
    private static int failures;

    /// <summary>记录真实被测值；保持各断言独立。</summary>
    public static void That(string id, bool ok)
    {
        checks++;
        if (!ok)
        {
            failures++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, ok }));
    }

    /// <summary>必须实际通过所有非空断言才返回零。</summary>
    public static int Finish(string arm)
    {
        bool passed = checks > 0 && failures == 0;
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", arm, checks, failures, passed }));
        return passed ? 0 : 1;
    }

    /// <summary>仅审实际编译程序集，包含非公开成员，历史A11选择器不在D02删减范围。</summary>
    public static void AssemblyAudit(Assembly assembly, string label)
    {
        Type[] types = assembly.GetTypes();
        string[] banned = { "DueFallbackResult", "FallbackStatus", "FallbackToReference" };
        That(label + ".oldTypesAbsent", !types.Any(type => banned.Contains(type.Name)));
        bool oldMember = types.Any(type => type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Any(member => banned.Contains(member.Name) || member.Name.Contains("FallbackToReference", StringComparison.OrdinalIgnoreCase)));
        That(label + ".oldMembersAbsent", !oldMember);
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assembly", name = assembly.GetName().Name, path = assembly.Location }));
    }

    /// <summary>校验真实A12后端所在字段不再可被步骤切换；单一实际Fish实例必须出现在簿上。</summary>
    public static void BookProvider(EntityDueBook book, string label)
    {
        FieldInfo[] fields = typeof(EntityDueBook).GetFields(BindingFlags.NonPublic | BindingFlags.Instance);
        FieldInfo[] schedulers = fields.Where(field => typeof(IAoiDeadlineScheduler).IsAssignableFrom(field.FieldType)).ToArray();
        That(label + ".singleFrozenFish", schedulers.Length == 1 && schedulers[0].IsInitOnly &&
            schedulers[0].GetValue(book) is FishMMODeadlineScheduler);
        That(label + ".providerKindImmutable", fields.Where(field => field.FieldType == typeof(DeadlineProviderKind))
            .All(field => field.IsInitOnly));
        That(label + ".providerIdentity", book.ProviderKind == DeadlineProviderKind.FishMMO &&
            book.ProviderId == DeadlineProviders.FishMMOProviderId);
    }

    /// <summary>固定、未引入真实世界的合成盒配置。</summary>
    public static ShapeConfig Shape => new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);

    /// <summary>固定预测时间和格宽，远离边界，确保测试时间由已知策略决定。</summary>
    public static DeadlineHostOptions Options => new()
    {
        Capacity = 8,
        CellWidth = 8,
        SafetyMargin = 0.25,
        TicksPerSecond = 1000,
        PredictionLimitTicks = 200,
        VisibleTicks = 200,
        PreloadTicks = 200,
        ExternalTicks = 200
    };

    /// <summary>简单连续可信速度计划。</summary>
    public static MotionPlan Plan(double vx, long revision) =>
        new(new Position(vx, 0, 0), 1000, revision, MotionTrust.GuaranteedLinear);
}
