namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>单实体预约或撤销操作的结果类别；失败时旧有效预约保持不变。</summary>
public enum DueUpdateStatus
{
    /// <summary>已建立新的有效预约。</summary>
    Scheduled,
    /// <summary>已按新运动版本或更早期限重新签发代表新票的预约。</summary>
    Rescheduled,
    /// <summary>请求与当前有效预约等价或试图放宽而保持原更早到期，未改票。</summary>
    Unchanged,
    /// <summary>当前实体的有效预约已撤销。</summary>
    Canceled,
    /// <summary>实体已静止停放，不持有周期性预约。</summary>
    Parked,
    /// <summary>同世界有效句柄但当前没有可撤销的预约。</summary>
    NotFound,
    /// <summary>句柄属主、槽或世代无效，未做任何修改。</summary>
    InvalidHandle,
    /// <summary>句柄世代低于同槽已见世代，未做任何修改。</summary>
    StaleGeneration,
    /// <summary>运动版本低于当前有效预约版本，未做任何修改。</summary>
    StaleMotion,
    /// <summary>运动版本、到期时刻或参数非法，未做任何修改。</summary>
    InvalidInput,
    /// <summary>调度器容量或内部票据拒绝，旧有效预约保持不变。</summary>
    Conflict
}
