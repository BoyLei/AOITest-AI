using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>固定 campaign 输入脚本的公共构造与分发；输入值取自已发布固定 campaign。</summary>
internal static class CampaignScripts
{
    public static List<CampaignFrameScript> BuildMotion()
    {
        return MotionScript.Build();
    }

    public static List<CampaignFrameScript> BuildJoint()
    {
        return JointScript.Build();
    }

    public static ShapeConfig Box(double x, double y, double z)
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(x, y, z), 0, 0);
    }

    public static MotionPlan Plan(double vx, double vy, double vz, long validUntil, long revision)
    {
        return new MotionPlan(new Position(vx, vy, vz), validUntil, revision, MotionTrust.GuaranteedLinear);
    }

    public static ViewRect Rect(int x, int z)
    {
        return new ViewRect(x * 8.0, z * 8.0, (x + 1) * 8.0 - 0.001, (z + 1) * 8.0 - 0.001);
    }

    public static ViewSpec View(int visualX, int visualZ, int preX, int preZ)
    {
        return new ViewSpec(Rect(visualX, visualZ), Rect(preX, preZ));
    }

    public static BakedCell Cell(int x, int z)
    {
        return new BakedCell(x, z);
    }

    public static Position Pos(double x, double y, double z)
    {
        return new Position(x, y, z);
    }
}
