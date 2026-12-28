using System;
using System.Collections.Generic;
namespace UnityEngine
{
    // Managed geometry substitute only; no actual Unity APIs are run.
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);
        public static Vector3 operator *(Vector3 a, float b) => new Vector3(a.x*b,a.y*b,a.z*b);
    }
    public struct Bounds
    {
        public Vector3 center, size;
        public Bounds(Vector3 center,Vector3 size) { this.center=center;this.size=size; }
        public Vector3 extents => size*.5f;
        public Vector3 min => center-extents;
        public Vector3 max => center+extents;
        public void Expand(float amount) { size += new Vector3(amount,amount,amount); }
        public bool Intersects(Bounds other) => min.x<=other.max.x && max.x>=other.min.x && min.y<=other.max.y && max.y>=other.min.y && min.z<=other.max.z && max.z>=other.min.z;
    }
}
namespace AOITest
{
    public interface IActiveAoiCandidate
    {
        void Build(UnityEngine.Bounds[] bodies,bool[] active);
        void Update(UnityEngine.Bounds[] bodies,bool[] active);
        void Query(UnityEngine.Bounds volume,List<int> results);
    }
}
