# 本轮 Review
- 自研 C# 检查覆盖 25 文件，Vendor 排除；Mirage 测试替身 transform 公共属性必须匹配原始 API，明确例外。检查器仅核验格式、控制块、访问级别、部分命名、类型中文 XML 注释存在性，不证明全部语义规则。
- 镜头新字段走原 dirty 判定；相机变化后 Evaluate 刷新真实 frustum，普通空间 AOI 仍以主节点逻辑位置为准；无理由重建实体目录或租约。
- FreeYaw：按 Q/E 旋转主观察者 yaw，开关关闭时禁用键盘旋转；Inspector yaw 可独立修改。
- MeasureEvery：每帧 Query 和 Classify；关闭后仅主节点移动/算法切换等条件重新查询，旋转只重算视锥统计。不是 FPS 限制。
- 主要风险：Scene 视锥的视觉呈现需实际 Editor Scene 复查；Unity 运行实际 23 字段回归待完成。当前未证实原错误根因。
- 保留既有 Smoke 逻辑及 API，未擅自改其他模块。部分较长方法、注释契约和 var 明确性需持续独立评审，未宣称所有规范均能机器强制。
