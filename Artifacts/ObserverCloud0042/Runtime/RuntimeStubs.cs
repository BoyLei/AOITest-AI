using System;
using System.Collections.Generic;
namespace UnityEngine
{
    public struct Vector2
    {
        public float x,y;
        public Vector2(float x,float y){this.x=x;this.y=y;}
        public float sqrMagnitude=>x*x+y*y;
        public static Vector2 operator -(Vector2 a,Vector2 b)=>new Vector2(a.x-b.x,a.y-b.y);
    }
    public struct Vector3
    {
        public float x,y,z;
        public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}
        public static Vector3 zero=>new Vector3();
        public static Vector3 up=>new Vector3(0,1,0);
        public static Vector3 operator +(Vector3 a,Vector3 b)=>new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);
        public static Vector3 operator -(Vector3 a,Vector3 b)=>new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);
        public static Vector3 operator *(Vector3 a,float b)=>new Vector3(a.x*b,a.y*b,a.z*b);
        public static Vector3 LerpUnclamped(Vector3 a,Vector3 b,float t)=>a+(b-a)*t;
        public static float Dot(Vector3 a,Vector3 b)=>a.x*b.x+a.y*b.y+a.z*b.z;
    }
    public struct Bounds
    {
        public Vector3 center,size;
        public Bounds(Vector3 center,Vector3 size){this.center=center;this.size=size;}
        public Vector3 extents=>size*.5f;
        public Vector3 min=>center-extents;
        public Vector3 max=>center+extents;
        public void Expand(float amount)=>Expand(new Vector3(amount,amount,amount));
        public void Expand(Vector3 amount){size+=amount;}
        public void Encapsulate(Vector3 point)
        {
            Vector3 a=min,b=max;
            var lower=new Vector3(Math.Min(a.x,point.x),Math.Min(a.y,point.y),Math.Min(a.z,point.z));
            var upper=new Vector3(Math.Max(b.x,point.x),Math.Max(b.y,point.y),Math.Max(b.z,point.z));
            center=(lower+upper)*.5f;size=upper-lower;
        }
        public bool Intersects(Bounds o)=>min.x<=o.max.x&&max.x>=o.min.x&&min.y<=o.max.y&&max.y>=o.min.y&&min.z<=o.max.z&&max.z>=o.min.z;
        public float SqrDistance(Vector3 p)
        {
            float x=Math.Max(0,Math.Max(min.x-p.x,p.x-max.x));
            float y=Math.Max(0,Math.Max(min.y-p.y,p.y-max.y));
            float z=Math.Max(0,Math.Max(min.z-p.z,p.z-max.z));
            return x*x+y*y+z*z;
        }
    }
    public static class Mathf
    {
        public static int Clamp(int v,int min,int max)=>Math.Clamp(v,min,max);
        public static float Clamp(float v,float min,float max)=>Math.Clamp(v,min,max);
        public static int Min(int a,int b)=>Math.Min(a,b);
        public static int Max(int a,int b)=>Math.Max(a,b);
        public static float Min(float a,float b)=>Math.Min(a,b);
        public static float Max(float a,float b)=>Math.Max(a,b);
        public static float Abs(float v)=>Math.Abs(v);
        public static float Sqrt(float v)=>MathF.Sqrt(v);
        public static int FloorToInt(float v)=>(int)Math.Floor(v);
        public static int CeilToInt(float v)=>(int)Math.Ceiling(v);
        public static float Lerp(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0,1);
    }
    public readonly struct Matrix4x4
    {
        private readonly float a,b,c,d;
        public Matrix4x4(float a,float b,float c,float d){this.a=a;this.b=b;this.c=c;this.d=d;}
        public static bool operator ==(Matrix4x4 x,Matrix4x4 y)=>x.Equals(y);
        public static bool operator !=(Matrix4x4 x,Matrix4x4 y)=>!x.Equals(y);
        public override bool Equals(object v)=>v is Matrix4x4 m&&a==m.a&&b==m.b&&c==m.c&&d==m.d;
        public override int GetHashCode()=>HashCode.Combine(a,b,c,d);
    }
    public sealed class Transform {public Vector3 position;}
    // Orthographic top-down camera analytical managed double. No engine / rendering.
    public sealed class Camera
    {
        public Transform transform=new Transform();
        public float nearClipPlane=1,farClipPlane=100,orthographicSize=12,aspect=1,Yaw;
        public Vector3 Right=>new Vector3(MathF.Cos(Yaw),0,MathF.Sin(Yaw));
        public Vector3 Up=>new Vector3(-MathF.Sin(Yaw),0,MathF.Cos(Yaw));
        public Matrix4x4 worldToCameraMatrix=>new Matrix4x4(transform.position.x,transform.position.y,transform.position.z,Yaw);
        public Matrix4x4 projectionMatrix=>new Matrix4x4(nearClipPlane,farClipPlane,orthographicSize,aspect);
        public Vector3 ViewportToWorldPoint(Vector3 p)=>transform.position+Right*((p.x-.5f)*2*orthographicSize*aspect)+Up*((p.y-.5f)*2*orthographicSize)+new Vector3(0,-p.z,0);
    }
    public struct Plane
    {
        public Vector3 n;public float d;
        public Plane(Vector3 n,float d){this.n=n;this.d=d;}
    }
    public static class GeometryUtility
    {
        public static void CalculateFrustumPlanes(Camera camera,Plane[] planes)
        {
            Vector3 p=camera.transform.position,r=camera.Right,u=camera.Up;
            planes[0]=new Plane(r,camera.orthographicSize*camera.aspect-Vector3.Dot(r,p));
            planes[1]=new Plane(r*(-1),camera.orthographicSize*camera.aspect+Vector3.Dot(r,p));
            planes[2]=new Plane(u,camera.orthographicSize-Vector3.Dot(u,p));
            planes[3]=new Plane(u*(-1),camera.orthographicSize+Vector3.Dot(u,p));
            planes[4]=new Plane(new Vector3(0,-1,0),p.y-camera.nearClipPlane);
            planes[5]=new Plane(new Vector3(0,1,0),camera.farClipPlane-p.y);
        }
        public static bool TestPlanesAABB(Plane[] planes,Bounds body)
        {
            foreach(Plane plane in planes)
            {
                Vector3 e=body.extents;
                float radius=Math.Abs(plane.n.x)*e.x+Math.Abs(plane.n.y)*e.y+Math.Abs(plane.n.z)*e.z;
                if(Vector3.Dot(plane.n,body.center)+plane.d+radius<0)return false;
            }
            return true;
        }
    }
}
namespace AOITest
{
    public interface IAoiCandidate
    {
        string Name{get;}
        void Build(UnityEngine.Bounds[] b);
        void Query(UnityEngine.Bounds b,List<int> ids);
    }
    public interface IAoiMovingCandidate:IAoiCandidate{void Update(UnityEngine.Bounds[] b);}
    public interface IActiveAoiCandidate:IAoiMovingCandidate
    {
        void Build(UnityEngine.Bounds[] b,bool[] active);
        void Update(UnityEngine.Bounds[] b,bool[] active);
    }
    // Only the real candidate required by this runtime test. Other registry algorithms are out-of-scope.
    internal static class AoiRegistry
    {
        public static List<IAoiCandidate> Create(float width=8)=>new List<IAoiCandidate>{new IncrementalLooseGridCandidate(width)};
    }
    public static class AoiDemo
    {
        public const int Bins=16;
        public static double Elapsed(long timestamp)=>0;
    }
}
