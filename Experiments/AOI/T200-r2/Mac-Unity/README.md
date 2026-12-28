# T200 r2｜Mac Unity 实机独立复验（固定200ms客户端）
[报告](Output/Mac-K-Report.md) · [阶段分位数](Output/timing.csv) · [跨平台对照](Output/cross-engine.csv)。17,689实体、8个独立Unity Editor进程，每臂960帧。平均17.6827→7.3319ms（−58.54%）；P95 37.9615→30.1000ms（−20.71%）。只测拥有真实200ms承诺的输入，不是整场游戏/线上表现帧率。两臂本机逐帧真值一致；与云端1,920帧的坐标位哈希不同，双观察者真值一致，不混合跨机耗时。

本目录属于独立实验，不是产品 Unity Assets。十个产品文件与上一笔 r2 冻结逐字节一致。验源：在 UnityProbe/Assets/Editor/Proof 下用 shasum -a 256 -c ../../../../Source/frozen-r2/product.sha256。复算时复制本目录到临时副本，把同一版本 Verification/performance/raw 的八份 K CSV 放进副本 Source/performance/raw，然后运行 python3 analyze_mac.py。历史严格逐位比较脚本按原样保留，它报告已披露的跨机差异，不是同机回归失败。

白名单只含实验源、独立 Unity 测试入口、功能/性能复算脚本、原始 CSV 与汇总、单组裁切后的通用环境摘录。完整编辑器日志、设备唯一标识、许可连接详情、缓存和任何凭据都不在本次提交。报告原文提到的其余私包诊断元数据未发布。原清理包 SHA256：47c4019cf89411b8e87bb245bd7571fdece60807f7e0451a886fb32438644274。
