using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>回放输入的基础域检查；错误输入直接抛出，不静默修正。</summary>
internal static class ReplayValidation
{
    public static bool IsFinite(double value)
    {
        return double.IsFinite(value);
    }

    public static bool IsFinite(Position position)
    {
        return IsFinite(position.X) && IsFinite(position.Y) && IsFinite(position.Z);
    }

    public static void RequireBuildParameters(WorldSession owner, long ticksPerSecond, double cellSize, int frameCount)
    {
        ReplayIdentity.RequireOwner(owner, nameof(owner));
        if (ticksPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ticksPerSecond), "ticks per second must be positive");
        }

        if (!IsFinite(cellSize) || cellSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cellSize), "cell size must be finite and positive");
        }

        if (frameCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), "frame count must be positive");
        }
    }

    public static void RequireTick(long tick, int frameCount, string parameterName)
    {
        if (tick < 0 || tick >= frameCount)
        {
            throw new ArgumentOutOfRangeException(parameterName, "tick must lie inside the replay frame range");
        }
    }

    public static void RequireFinitePosition(Position position, string parameterName)
    {
        if (!IsFinite(position))
        {
            throw new ArgumentOutOfRangeException(parameterName, "position must be finite");
        }
    }

    public static void RequireShape(ShapeConfig shape, string parameterName)
    {
        if (!IsFinite(shape.LocalCenter) || !IsFinite(shape.Size) || !IsFinite(shape.Radius) || !IsFinite(shape.Height))
        {
            throw new ArgumentOutOfRangeException(parameterName, "shape fields must be finite");
        }

        switch (shape.Kind)
        {
            case ShapeKind.Box:
                if (shape.Size.X <= 0 || shape.Size.Y <= 0 || shape.Size.Z <= 0)
                {
                    throw new ArgumentOutOfRangeException(parameterName, "box size must be positive on every axis");
                }

                break;
            case ShapeKind.Sphere:
                if (shape.Radius <= 0)
                {
                    throw new ArgumentOutOfRangeException(parameterName, "sphere radius must be positive");
                }

                break;
            case ShapeKind.Capsule:
                if (shape.Radius <= 0 || shape.Height < 2 * shape.Radius)
                {
                    throw new ArgumentOutOfRangeException(parameterName, "capsule radius must be positive and height must include both caps");
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(parameterName, "shape kind is not supported");
        }
    }

    public static void RequireView(ViewSpec view, string parameterName)
    {
        RequireRect(view.Visible, parameterName + ".Visible");
        RequireRect(view.Preload, parameterName + ".Preload");
        if (view.Visible.MinX < view.Preload.MinX || view.Visible.MaxX > view.Preload.MaxX ||
            view.Visible.MinZ < view.Preload.MinZ || view.Visible.MaxZ > view.Preload.MaxZ)
        {
            throw new ArgumentOutOfRangeException(parameterName, "preload must contain visible");
        }
    }

    private static void RequireRect(ViewRect rect, string parameterName)
    {
        if (!IsFinite(rect.MinX) || !IsFinite(rect.MinZ) || !IsFinite(rect.MaxX) || !IsFinite(rect.MaxZ) ||
            rect.MinX > rect.MaxX || rect.MinZ > rect.MaxZ)
        {
            throw new ArgumentOutOfRangeException(parameterName, "rect must be finite and ordered");
        }
    }
}
