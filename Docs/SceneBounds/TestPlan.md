# Scene Bounds 验收
## 云端（完成）
.NET SDK 10.0.100，项目自有 CSharpStyleGate 3/3 零违规；运行实际新增 C# 和 GitHub 224cebf 的完整 EntityData/EntityCatalog 文件；Unity 数学对象、Editor 回调及 AoiDemo 其他字段为最小替身，最终30个命名断言成功。真实逻辑实现生成17,689活实体，全部/近处真实Bounds、死亡/重生、尺寸坐标变化、Boss中心外身体入圆和独立XZ对照、开关重复、Repaint/Scene 条件、基准/禁用目标/重建护栏、PlayMode退出解绑、不改目录/租约、绘图状态恢复。CloudTest.txt为原始结果。云端 Unity 未安装，实际 Editor API、GUI交互、像素、三后端实际验证待Mac。Mac最新全局规范已在开始任务前核对digest46b2cb8320e73cfd；云端旧全局副本非当前，不冒称已安装最新规范；本次使用现行规则及GitHub项目门禁。
## Mac Unity 真实待验（同一Editor，串行）
1. 核对当前工程与224cebf基线差异，把新文件和最小Inspector hook合入；新meta唯一、保留相机修改。Unity导入编译及原样式门禁。
2. PlayMode：先读权威目录数量和Bounds（真实目录字段/方法，不使用Renderer）；不勾选时不产生框。开启默认30m附近；核对真实AABB∩主节点XZ圆，包含Boss中心外身体进入范围；可调半径。选择显式All后抽查不同半径高度实际框与胶囊逻辑AABB一致，即使实体无表现租约。选择其他Hierarchy节点框仍在、GameView无框、关闭后框消失，重复开启只一份回调。
3. GO/GPU/Pooled切换框集合不依赖呈现方式；死亡后消失、新身份重生后出现、移位/尺寸改变后读实际AABB；抽查AOI状态和租约未被诊断修改。
4. 内部benchmark、禁用target、重建、probe，CopySceneBounds返回false；关闭时无Scene/PlayMode回调订阅。实际退出PlayMode且无域重载时仍解绑、回到EditMode不开启。
5. 输出Scene截图及Game对照；不要用云模拟冒充Unity运行或像素验证。All模式可能显著耗时，不将绘制成本计入算法性能。
