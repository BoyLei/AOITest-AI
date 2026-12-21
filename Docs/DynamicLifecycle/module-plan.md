# AOITest 逻辑怪物死亡与重生
Goal：固定格起点上的怪物在确定种子下随机死亡，独立随机延时后重生，真实撤销/恢复空间登记及表现租约。
调用链：AoiDemo.Update → EntityLifecycle.Advance → EntityCatalog 标记/重新身份 → EntityMotion/Bounds 双缓冲 → 六种候选适配器 Update → SelectedAoi.Query → CapsuleLeases.MoveDynamic → Publish。
职责：固定逻辑 slot 保留纹理/出生格映射，新 EntityId 标识每次生命；旧 ID 拒绝死亡命令。Lifecycle 每帧扫描、单位为每存活怪每秒死亡概率率，同帧不发生同槽死亡与重生，重生后恢复独立运动。Active mask 双缓冲；Linear 在生命周期模式构建密集 ID 集，其他增量索引处理真实移除/加入，Mirror 批量重填；既有全活移动基准不改变。租约按身份与 alive 检查并成对回收重借；Vision 活动生命周期期间隔离关闭避免旧球。
任务：1.生命周期和身份；2.六适配器注册更新；3.帧入口、租约和面板；4.集中静态、独立动态与原回归验收。
约束：不改 Vendor/Project3D/原始 benchmark 文件和算法语义，不启动第二个 Unity，保留用户未提交内容。
验收：死亡排除于查询、租约和三态；同 slot 重生身份更新、过期命令无效；固定种子和 dt 可复现；六适配器与独立 oracle 一致、记录动态更新成本；参数可在 inspector 改；停用时停止新增死亡并让已死怪正常重生；切算法/渲染不破坏身份。原全活 benchmark 可运行。
