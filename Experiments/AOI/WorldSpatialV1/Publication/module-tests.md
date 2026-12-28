# A18 验证和复现

## 指定命令与结果

在工程根目录执行（无第三方新依赖；SelfTest 目录下 NuGet.Config 清空远程源）：

```bash
dotnet run --project Experiments/AOI/WorldSpatialV1/Publication/SelfTest/SelfTest.csproj -c Release
```

实测退出码 0，12 个自测用例全部 PASS，汇总 `checks=689, failures=0`；输出存于 `evidence/author.stdout`。TreatWarningsAsErrors 开启，编译无警告错误。

## 正反自测覆盖

| 用例 | 核对点 |
| --- | --- |
| suspended-remove-add-sees-previous-batch | 假后端在提交期删旧/加新各次写前挂起查询：版本仍为旧版、旧格成员完整、新格仍不可见；提交后多层一次切换且重复读一致 |
| commit-publishes-all-layers-and-cells | Static/Fine/Coarse/Large 共 12 格一次提交全可见；共置去重；短缓冲 InsufficientCapacity 不改写目标；二次批只改实际受影响的格 |
| abort-and-failed-commit-do-not-leak | Abort 丢弃删旧/加新且不泄漏到后续版本；注入加新失败后异常原样抛出、旧版本可读、待发批清除、同批重试成功 |
| net-noop-publishes-nothing | 同批删后加回、新增后移除净差为零：版本不增、无通知、无日志；重复新增只记一次 |
| notice-reads-published-and-reentrant-writes-wait | 回调读到新提交版本；回调内 Stage 排队、嵌套 Commit 返回 Reentrant、下一提交才发布重入写入；两观察者各自消费净差 |
| abort-inside-notice-drops-only-next-writes | 回调内 Abort 只丢弃下一批登记，已发布版本和当前可见格保持 |
| throwing-observer-does-not-block-others | 一个观察者通知抛错仍继续通知另一观察者并原样抛出首错；两游标各自独立；发布标志复位后续可提交 |
| slow-observer-cursor-and-gap-local-rebuild | 两观察者游标独立；日志容量 2 时慢观察者跳版返回 Gap；快观察者不重放旧版；慢观察者只读本方关注格重建后仅推进本人游标；未注册/异界身份拒绝 |
| consume-capacity-and-replay-consistency | 消费容量不足不前进不写目标；重试取得完整净差集；重复消费 UpToDate；下一版本仅含新版净差 |
| registration-and-input-validation | 构造参数负控（空世界、空存储、同存储、零历史容量、负初始版）；错世界/负槽/零世代/未定义层被拒且不入批；重复注册冲突；版本上限 Conflict 不回绕 |
| commit-replays-net-deltas-not-full-copy | 200 条既有成员下移动 1 实体：旧已提交副本与工作副本各仅 2 次成员写（应用/重放净差），其他成员保持 |
| versions-are-monotonic-on-rebuild | Abort 不改版本；重建以旧已发布版本为起点继续 +1，版本不回拨 |

## 未验证项

- 未做多线程/并发读写压力（本卡不启用线程，单写者契约）；未运行 Unity 或 Unity 测试。
- 未改公共契约，未做 A21/A23/A24 整帧集成、观察者区带归约或独立测试方 HYF 用例；独立独测与审核由后续角色执行。
- 本机 preflight 报入口 STALE（`~/.codebuddy/CODEBUDDY.md`）；未修改安装，按当前仓库与规范正文完成本卡。
