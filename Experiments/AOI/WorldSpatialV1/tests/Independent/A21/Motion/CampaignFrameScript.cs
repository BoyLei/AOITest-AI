using System.Collections.Generic;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>固定 campaign 单帧输入脚本：逻辑时刻、类别与顺序操作。</summary>
internal sealed class CampaignFrameScript
{
    public long Tick { get; init; }

    public string Kind { get; init; } = "";

    public List<ModelOp> Ops { get; init; } = new List<ModelOp>();
}
