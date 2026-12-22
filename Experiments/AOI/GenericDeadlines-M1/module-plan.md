# M1：通用绝对期限接口
目标：不改候选、场景、全局配置或 T200，让世界用一个无厂商依赖的接口预约、撤票与稳定领取到期项。设计基准 OptionalDeadlineScheduler-R1.md (911de459987859948de806beb5039dd304e5b366bca16eaef74e82048b5a8b12)。

读取过真实 AoiRegistry / IAoiMovingCandidate / IActiveAoiCandidate / SelectedAoi：注册探测可空，而且真实观测有 Begin/Flush/Seal/Abort。M1 不接入；仅用测试夹具说明物理取票和实际确认的间隙。
- M1a：值类型 owner、不可伪造其他实例的票、due；公共接口与可由另一程序集继承的发票基类。通过条件：独立 fake 能用；无第三方/Unity 类型。
- M1b：预分配稳定索引小顶堆，按绝对 due、成功入队序；重排、失败、实例和 epoch、时钟界限、容量与 Dispose。通过条件：接口黑盒逐票一致；预热后不分配，不出现无界墓碑。
- M1c：独立于真 AOI 的契约夹具及追踪器；覆盖 ready 后改约、部分领取、Abort / 新实际检查、同帧换源、同格复用、上限、allocated bytes、17,689 同时到期。候选库、M2 与产品 M3 非此轮。

