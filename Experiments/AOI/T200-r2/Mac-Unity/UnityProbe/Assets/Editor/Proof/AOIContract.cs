using System.Collections.Generic;
namespace AOITest
{
    public interface IActiveAoiCandidate
    {
        void Build(UnityEngine.Bounds[] bodies,bool[] active);
        void Update(UnityEngine.Bounds[] bodies,bool[] active);
        void Query(UnityEngine.Bounds volume,List<int> results);
    }
}
