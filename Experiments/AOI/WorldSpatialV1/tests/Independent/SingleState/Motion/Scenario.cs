using System;
using System.Linq;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>冻结原始值，不借用产品类型、几何或时钟计算。</summary>
    internal readonly record struct Point(double X, double Y, double Z);

    /// <summary>无旋转或绕 Y 轴四分之一转的四元数。</summary>
    internal readonly record struct Facing(double X, double Y, double Z, double W)
    {
        internal static Facing Identity => new(0, 0, 0, 1);
        internal static Facing Yaw90 => new(0, Math.Sqrt(.5), 0, Math.Sqrt(.5));
    }

    /// <summary>当前小样用到的冷体型，盒尺寸为全长。</summary>
    internal readonly record struct Body(string Kind, Point Center, Point Size, double Radius, double Height)
    {
        internal static Body Unit => new("Box", default, new Point(1, 1, 1), 0, 0);
        internal static Body Sphere => new("Sphere", default, default, .625, 0);
    }

    /// <summary>宿主保证的恒速直线计划。</summary>
    internal readonly record struct Prediction(Point Velocity, long End, long Revision, string Trust = "GuaranteedLinear");

    /// <summary>独立闭格坐标，层来自世界设置或 A07 路由。</summary>
    internal readonly record struct Cell(int X, int Z);

    /// <summary>可见或仅预载视域的世界坐标矩形。</summary>
    internal readonly record struct Rect(double MinX, double MinZ, double MaxX, double MaxZ)
    {
        internal static Rect At(int x) => new(8 * x, 0, 8 * (x + 1) - .001, 7.999);
        internal bool Includes(Cell cell) => cell.X >= Math.Floor(MinX / 8) && cell.X <= Math.Floor(MaxX / 8)
            && cell.Z >= Math.Floor(MinZ / 8) && cell.Z <= Math.Floor(MaxZ / 8);
    }

    /// <summary>同一观察者的互斥判定，精判额外固定高度范围。</summary>
    internal readonly record struct Watch(Rect Visible, Rect Preload, double MinY = -2, double MaxY = 2);

    /// <summary>按数组出现顺序提交的单个业务命令，Id 仅在该世界和对象种类内有效。</summary>
    internal sealed record Command(string Op, int Id = 1, Point? Position = null, Body? Shape = null,
        Facing? Rotation = null, Prediction? Plan = null, Watch? View = null, Cell[]? Coverage = null);

    /// <summary>一整拍的实际输入。注入只用于错修订子例，位于读取拍前状态之后、受理之前。</summary>
    internal sealed record Input(long Tick, Command[] Commands, bool InjectWrongReservation = false)
    {
        public bool DirectEligible => Commands.Length > 0 && Commands.All(c => c.Op == "SetPosition")
            && Commands.Select(c => c.Id).Distinct().Count() == Commands.Length;
    }

    /// <summary>获审案例的手定分支，执行器只消费 Input，不据此选择提交路径。</summary>
    internal sealed record Step(Input Input, bool PoseOnly = false, bool Turn = false, bool Consume = false,
        long? IssueUntil = null, bool? ExactPath = null, bool? OnPath = null, bool CancelSubscription = false);

    /// <summary>每个子例独立建世界，显式冻结生产配置的实际入参。</summary>
    internal sealed record Settings(long StartTick, long PreloadTicks, long ExternalTicks, int FineCellLimit,
        double CellWidth = 8, double SafetyMargin = .25, string Layer = "Coarse", long TicksPerSecond = 1000,
        long PredictionLimitTicks = 200, long VisibleTicks = 200, int CoarseCellLimit = 16, int CoarseRatio = 2,
        int Capacity = 64, int FishSpokes = 256, bool PredictionEnabled = true, string Provider = "FishMMO");

    /// <summary>一条带独立身份的完整运行轨迹。</summary>
    internal sealed record Scenario(string Id, Settings Settings, Step[] Steps);
}
