# 真实 Mac Unity Scene 实体 Bounds 验收

2026-12-22 00:19 SGT；狗子；Unity 2022.3.62f3c1 / Metal。云端 v2 30/30 和双评审在合入前完成。本次在同一已打开 AOITest Editor 原生 Refresh 之后串行执行，未另开或重启 Editor。最后真实测试 PASS，退出 PlayMode 并运行原窗口焦点/选择恢复代码。

| 检查 | 实际结果 |
|---|---|
| 默认关闭 | SceneView.duringSceneGui 的真实 delegate 没有诊断回调 |
| 开关/重复开启 | 仅注册一次，关闭即解绑，再开启一次 |
| Near 30m / Near 15m / All | 1287 / 336 / 17662 活体 Bounds，与权威 EntityCatalog 真值逐项多重集合对比 |
| Boss | 中心距主节点32m，实际半径4m、高8m，真实 AABB 与30m圆相交，包含 |
| 死亡 / 复活 | 死亡后排除，复活新身份，真实 Bounds 恢复 |
| 三渲染器 | 实际 RendererMode 0/1/2 与请求一致；重建期间 Copy 拒绝、清空结果；实际 Evaluate/Publish 后同一权威目录与 All 真值一致 |
| 选择其他节点 | 选中 Observer Camera，SceneView回调仍注册 |
| 真实 Scene GUI | 原生 Window/General/Scene + Focus/Repaint 后实际回调复用容器填充1287个 Bounds；逐项 Handles.DrawWireCube 路径源码确认，不等于像素 |
| 退出 | 保持开启至自动退出 PlayMode，EditMode 实际 delegate 解绑 |

All 是实际活实体数（随机死生开启，非17,689总逻辑槽位）；本次为功能检查，不测性能。未得到可明确对应 AOITest 的窗口截图（CGWindowList无匹配窗口ID），不能声称已检查真实屏幕线框像素、颜色或图形布局。可按 Scene Inspector 开关实际查看，无需重启。全量All增加Scene开销；默认关闭且near30。

## 实际过程

1. 16:17:21Z Refresh PASS。第一轮前半通过，切换渲染器后同步立即复制Bounds触发产品重建保护，测试误将保护期当稳定期，导致FAIL。保存原测试及报告，未修改生产功能。
2. 测试修正先断言重建保护及清空，再调用实际 Evaluate/Publish。16:18:10Z Refresh PASS；三后端与退出全通过，Scene tab未刷新回调，报告PARTIAL，保留。
3. 16:19:22Z Refresh PASS；明确实际 RendererMode、切换进入重建guard，使用 AOITest 原生Scene窗口 Focus/Repaint，真实Scene buffer=1287，最终PASS。未重启，仅自动退出PlayMode。
4. 复用旧相机Refresh入口后，已归回旧性能原RefreshStatus证据并校验旧证据 SHA256 一致。

## 入口与证据

Editor-only源码 Assets/Editor/AOITest/AoiSceneBoundsRegression.cs；菜单 AOITest/Run scene bounds regression。已有Editor AOITest干净场景、EditMode写入 Artifacts/SceneBoundsRegression-20261222/RunRequested.txt（新鲜UTC）即可；自动串行测试退出；不得在其他测试运行期间触发。真实报告：[UnitySceneBoundsRegression.txt](../../Artifacts/SceneBoundsRegression-20261222/UnitySceneBoundsRegression.txt)；旧FAIL/PARTIAL及刷新证据同目录；[Evidence-SHA256.txt](../../Artifacts/SceneBoundsRegression-20261222/Evidence-SHA256.txt)。待独立验收及Lei确认。
