using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 以稳定槽位及活动掩码更新索引；调用方保证输入快照在下一次调用前不变。
    /// false 的槽位不得出现在候选结果中。
    /// </summary>
    public interface IActiveAoiCandidate : IAoiMovingCandidate
    {
        void Build(Bounds[] bodies, bool[] active);
        void Update(Bounds[] updated, bool[] active);
    }
}
