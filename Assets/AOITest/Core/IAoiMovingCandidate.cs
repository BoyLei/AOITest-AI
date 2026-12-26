using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 接收同一实体顺序、同一长度的下一帧包围盒快照；两次更新之间快照保持稳定。
    /// </summary>
    public interface IAoiMovingCandidate : IAoiCandidate
    {
        void Update(Bounds[] updated);
    }
}
