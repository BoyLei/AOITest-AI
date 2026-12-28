# L1 云端 Linux 串行性能套件 v2（不是测速结果）
**Mac 仅运行三个独立功能任务。性能统一由阿飞在云端 Linux Release 串行运行。** 本包不带产品结果，不读 CodeBuddy 自测作为 oracle，不以 v1 Mac-only 入口放行。与功能包独立冻结，可单独提交/双审；原 r2 + N/L/G/GL 的五臂性能什么时候运行由阿飞决定。没有已核回执或双审，不启动产品。本包的构建/自测只检查工具，不代表修正产品通过。
## 交换与放行
1. 阿飞登记两个**各自**双审通过的测试清单 SHA256（功能 MANIFEST.sha256 文件内容的哈希、性能 PERF-MANIFEST.sha256 文件内容的哈希）。本版唯一功能清单 SHA 是 152abfb7c1f8a7bda19fa922b11453a1a5d7e2802c63b2d73b174f2971ac71b2。每个包的两席独立；复核的是日志与源文件，不允许把同一人重复计作两席。不要取上传包自报的“已通过”作为审核依据。
2. Mac 的 HYF2/3/4 分别做 geometry/lifecycle/fulltrack。三者都使用同一 campaign.json、同一已审功能包和同一 22 源修正版。功能源码 ZIP 固定 **53caefd07b3baec899e9c19b7babfb166318c7ddc8d697eae268b4b846c78000**，产品内清单 **04b941ebe5921cfe7fc8d089cbc9d8c497813f34a7c9ec91d31cabc73782ff78**；原 r2 十源清单 **7e3740d2e56877cfc5decddf0a4448e91de1dbe228f8d1a5b823c28765adf1fc**。本轮 L1 合同 47d76b274f56edb82aae533632f306ff9dbcdb3c209166e9ade5b949bcb732d1。功能退出不足三个或从不同轮次合并，不放行。
3. 在 Mac 将三个结果的**相对层级完整**合在同一目录（含最初的 campaign.json），使用已审功能包离线 verify，然后只打包证据而非编译目录：
   `python3 -B export_evidence.py --bundle /F --results /CAMPAIGN --function-sha "$FSHA" --campaign "$CID" --output /private/functional-evidence.zip`。该命令不执行候选。交付 ZIP 到项目私有位置，并**单独**向阿飞提供外部收到的内容 SHA 和 campaign UUID。云端不用 Mac 的进程、绝对路径或程序。
4. 底线：三包 PASS 的固定路径必须是各自的 R.tsv 与 artifact.json；artifact 与回执必须绑定同一功能清单、source、campaign，三次 Mac/.NET10 执行 ID 唯一。交付每包五臂 TSV/JSONL/err，R/candidate 的 build.log/build.err，生命周期还含 RED 编译日志与 red0、red1、red2 的 stdout/stderr/jsonl 与非零(3)退出码。只有 R 的满轨观测 sidecar 等约定为空的文件可为空，生命周期各臂有 1 条双观察者共用同一真实位姿的观测，不可替代实际语义 TSV。离线核验 R/N/G/L/GL 各自真实输出，Geometry 38+3、Lifecycle 324+3+5+1+3+1=337、满轨 312 帧/双观察者的实际计数、分类命中、按需 B 的外部证据和旧版必须失败的 3 条反例，再用固定功能套件的离线 verify 复核。读取外部目录/越路径、少日志、串表、同一个 {} 当多项结果、掉一臂全都拒绝。
5. 收据和日志并非硬件签名。阿飞负责从原执行端确认 campaign、传来归档的摘要，独立打开两席报告并检查候选/套件版本一致，再保存 release.json。operator 在可信通道取得并传入 release.json SHA；不能仅信该文件内的 PASS 字样。release JSON 根字段：`function_sha, perf_sha, product_sha`（22源清单）、`campaign, evidence_zip_sha, execution_target:"cloud-linux-serial"`，以及 `functional`、`performance` 各含至少两条 `{"seat":"独立席名","result":"PASS","manifest_sha":"该包清单完整SHA","evidence_url":"https://…"}`。内部不联网、不替人签发审查。
6. Linux 用**干净解压**的已审功能包 /F，不要带未归档文件；性能包是本文件目录。使用显式摘要和已允许绑定的 CPU（例子中的 8 需按 cgroup 实际可用值替换）。从受信的工具包代码运行，不要把函数包、源 ZIP 和结果 ZIP 混成一个文件：
```sh
python3 -B run.py --bundle "$F" --function-sha "$FSHA" --perf-sha "$PSHA" \
 --source-zip "$CORRECTED_ZIP" --evidence-zip "$RESULTS_ZIP" --evidence-sha "$ESHA" \
 --campaign "$CID" --release-json "$RELEASE" --release-sha "$RSHA" --cpu 8 --output "$NEW_DIR" --verify-only
```
这一步只验证数据，不启动产品。正式获准后移除 `--verify-only`。限 Linux、Python 3.9+、.NET 10 SDK；一个公共锁 + 同核串行，原样记录 cgroup 可用 CPU、实绑 CPU、CPU 模型、环境、负载、所有进程顺序；不能代替人工隔离其他系统负载。不在 Mac 跑性能，不改变默认实现。
## 数据与对照
- 17,689 存活，0/10/100% 对应 0/1,769/17,689 移动，60Hz 固定 200ms 客户端连续行进，两个观察者。死亡换代在独立生命周期/满轨功能测试，稳态性能负载不能替代周期开销。夹具输入生成不在计时内。
- 参考 R2 与同一修正版 N（不开）、L（中心发布）、G（观察格分类）、GL 两者。必须将 R2→N 与 N→L/G/GL 分开。BodyDirty 开，不接时间轮，不把研究计数缺失假填0。
- 2 种子镜像 5 臂，功能先于计时，先 30 个 audit 独立进程逐帧逐实体核真实 B、两个观察者、区带/事件/发布；再 60 个 timed 进程，各预热 60、正式记录 240 帧，末帧计时外验证终态，逐帧工作量和对应 audit 相同。独立回放外，计时不跑全场 oracle。
- 分阶段/完整 ms 的 mean/P50/P95/P99/max 与四对去噪比较；续签帧、普通帧分开，保留原始 CSV、原始尖峰、重复间样本差、GC 各代与分配、活堆/RSS 首尾（非独占表内存/整机GC）。包含驱动适配开销；不同平台和更旧报告不得外推。
- **预测和观察两侧都分母清楚**。预测：TotalT200MemberChecks 为实际逐键遍历，TotalT200NominalCoveredMembers 为证明覆盖量，TotalT200RectangleProofPasses 为成功证明数；原r2在移动时必须出现真实遍历，候选为O(1)时应有证明但不访问逐键。观察：TotalKeys 为真实分类器单键读、TotalObserverNominalCoveredMembers 为名义覆盖，TotalObserverRectangleProofPasses 不是命中次数。双观察者的 main/remote_bucket_visits 是实际桶成员读；独立 audit 记录 Full/Out/Mixed/无法证明、读 B、判定的实际次数。对原r2真实键记录可比较；没有新研究字段的是 NA。产品未暴露的同帧 B 重用/表内存等不伪造。
- 性能状态仅 MEASURED/FAIL；不是自动通过或切换默认。mean/P95 四对同向且效果超过重复中位噪声也只标方向一致；P99/最大值另报。
## 工具作者的自检
两适配器 Release 仅编译、0 产品执行；合成 gate 负控（串 campaign/粘贴回执/缺臂/重算摘要后改真值和观察者等）、CSV 验证器（正例与15反例）。伪造的最小形状样例有明确 SYNTHETIC 标注，它不能被完整功能 verifier 或受信发布者当作实际结果。运行 `PYTHONDONTWRITEBYTECODE=1 python3 test_evidence_gate.py`、`python3 -B test_validator.py` 只测试工具。