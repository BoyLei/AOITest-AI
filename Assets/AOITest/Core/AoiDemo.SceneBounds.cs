#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    /// <summary>提供仅在编辑器编译的实体真实包围盒只读诊断入口。</summary>
    public sealed partial class AoiDemo
    {
        /// <summary>
        /// 将当前权威目录中的活动Bounds复制至调用方复用的容器。
        /// 非PlayMode、测试基准或正在重建时返回false；不改变任何实体、索引或租约。
        /// </summary>
        public bool CopySceneBounds(List<Bounds> results, bool nearbyOnly, float radius)
        {
            results.Clear();
            if (!Application.isPlaying || !isActiveAndEnabled || entities == null || rebuilding || benchmarkRunning || ParameterProbe || legacySmoke)
            {
                return false;
            }

            Vector2 center = Target;
            radius = AoiConfig.FiniteClamp(radius, 1, 500, 30);
            float radiusSquared = radius * radius;
            for (int slot = 0; slot < entities.Count; slot++)
            {
                if (!entities.IsAlive(slot))
                {
                    continue;
                }

                Bounds body = entities[slot].Bounds;
                if (nearbyOnly)
                {
                    // 以真实包围盒与主节点的XZ诊断圆相交判断，Boss中心在外仍可能命中。
                    // 此过滤仅改变绘制范围，不读取或改变AOI三态。
                    Vector3 min = body.min, max = body.max;
                    float dx = Mathf.Max(0, Mathf.Max(min.x - center.x, center.x - max.x));
                    float dz = Mathf.Max(0, Mathf.Max(min.z - center.y, center.y - max.z));
                    if (dx * dx + dz * dz > radiusSquared)
                    {
                        continue;
                    }
                }

                results.Add(body);
            }

            return true;
        }
    }
}
#endif
