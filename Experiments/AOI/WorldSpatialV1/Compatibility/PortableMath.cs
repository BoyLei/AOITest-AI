using System;

namespace WorldSpatial.V1.Compatibility
{
    /// <summary>Exact IEEE-754 adjacent binary64 values for runtimes without Math.BitIncrement/Decrement.</summary>
    internal static class PortableMath
    {
        internal static double BitIncrement(double value)
        {
            if (double.IsNaN(value) || double.IsPositiveInfinity(value))
            {
                return value;
            }
            if (value == 0.0)
            {
                return double.Epsilon;
            }
            long bits = BitConverter.DoubleToInt64Bits(value);
            return BitConverter.Int64BitsToDouble(value < 0.0 ? bits - 1 : bits + 1);
        }

        internal static double BitDecrement(double value)
        {
            if (double.IsNaN(value) || double.IsNegativeInfinity(value))
            {
                return value;
            }
            if (value == 0.0)
            {
                return -double.Epsilon;
            }
            long bits = BitConverter.DoubleToInt64Bits(value);
            return BitConverter.Int64BitsToDouble(value < 0.0 ? bits + 1 : bits - 1);
        }
    }
}
