using System;

namespace O2.Horizon
{
    [Serializable]
    public struct CellCoord : IEquatable<CellCoord>, IComparable<CellCoord>
    {
        public int X;
        public int Z;

        public CellCoord(int x, int z)
        {
            X = x;
            Z = z;
        }

        public bool Equals(CellCoord other) => X == other.X && Z == other.Z;

        public override bool Equals(object obj) => obj is CellCoord other && Equals(other);

        public override int GetHashCode() => unchecked(X * 73856093 ^ Z * 19349663);

        public int CompareTo(CellCoord other)
        {
            int c = X.CompareTo(other.X);
            return c != 0 ? c : Z.CompareTo(other.Z);
        }

        public static bool operator ==(CellCoord a, CellCoord b) => a.Equals(b);
        public static bool operator !=(CellCoord a, CellCoord b) => !a.Equals(b);

        public override string ToString() => $"({X},{Z})";
    }
}
