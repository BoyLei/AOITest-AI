using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>固定字节序的 SHA-256 摘要写入器，避免格式化文化差异。</summary>
internal sealed class ReplayDigestWriter : IDisposable
{
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public void Add(long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        hash.AppendData(buffer);
    }

    public void Add(int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        hash.AppendData(buffer);
    }

    public void Add(bool value)
    {
        Span<byte> buffer = stackalloc byte[1];
        buffer[0] = value ? (byte)1 : (byte)0;
        hash.AppendData(buffer);
    }

    public void Add(double value)
    {
        Add(BitConverter.DoubleToInt64Bits(value));
    }

    public void Add(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Add(bytes.Length);
        hash.AppendData(bytes);
    }

    public void Add(Position value)
    {
        Add(value.X);
        Add(value.Y);
        Add(value.Z);
    }

    public void Add(EntityHandle handle)
    {
        Add(handle.Owner.WorldId);
        Add(handle.Owner.SessionId);
        Add(handle.Slot);
        Add(handle.Generation);
    }

    public void Add(ObserverHandle handle)
    {
        Add(handle.Owner.WorldId);
        Add(handle.Owner.SessionId);
        Add(handle.Slot);
        Add(handle.Generation);
    }

    public void Add(ViewRect rect)
    {
        Add(rect.MinX);
        Add(rect.MinZ);
        Add(rect.MaxX);
        Add(rect.MaxZ);
    }

    public void Add(ShapeConfig shape)
    {
        Add((int)shape.Kind);
        Add(shape.LocalCenter);
        Add(shape.Size);
        Add(shape.Radius);
        Add(shape.Height);
    }

    public void Add(ViewSpec view)
    {
        Add(view.Visible);
        Add(view.Preload);
        Add(view.VisibleFootprint != null);
        Add(view.PreloadFootprint != null);
    }

    public string Finish()
    {
        byte[] result = hash.GetHashAndReset();
        return Convert.ToHexString(result).ToLowerInvariant();
    }

    public void Dispose()
    {
        hash.Dispose();
    }
}
