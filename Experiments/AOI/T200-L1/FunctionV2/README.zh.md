# HYF 只执行：L1 B 按需 / 观察格预分类独立验收
**不是结果。** 套件作者这里未运行修正产品或性能。请求两名评审对同一 MANIFEST.sha256 的SHA放行后才能发起；不改生产、默认开关、BodyDirty、时间轮。只使用本地 HYF2、3、4，HYF1 留给用户。
## 准备
本机需 Python >=3.9、已装 .NET 10 SDK、已持有完整修正源（22件）与旧失败候选5文件备份。套件已含原 r2 10源、真实几何stub。读取项目已有的 legacy five 备份时不改原文件，run.py 只逐文件比指纹并复制到本次结果目录。不要下载新库、不要把路径替换成 Unity 工程，也不要把平台变动混入性能比较。
所有命令在同一**新解压**套件根目录执行，SUITE 必须是阿飞交来的独立外部 SHA，不要临场从被测包现算来充当预期；SRC 指向解压22件根；RESULTS 是本次独立新绝对目录；OLD 指向原 Mac 五文件备份（可为上一层目录，能定位完全相符SHA）。HYF1 不参与。
```sh
# 由协调者填入同一个实际路径后，一次性建立本次 campaign
export SUITE="<双审相同的 MANIFEST.sha256 文件哈希>"
export SRC="<修正22源解压目录>" RESULTS="<本次新结果目录>" OLD="<旧失败5文件备份目录>"
python3 run.py init --results "$RESULTS" --suite-sha "$SUITE"
```
## 三个正确性执行包（可并行；不得同时跑性能）
1. **HYF2：几何、观察者和 G 分类。** `python3 run.py geometry --source "$SRC" --results "$RESULTS" --suite-sha "$SUITE"`。38个观察者场景加 3 个预测层物理格键／名义覆盖键／成功证明校准（41行）。真实公开接口场景 × R/N/G/L/GL；独立几何真值、负格、接触、越界、Y、尖端、同一实体多格、大体、任意谓词，实际桶成员读取校准。每个进入哪条分支单独出证。注意人工30条 oracle 素材只供资料（含不可用公开调用制造的无效登记证）；不冒充运行。
2. **HYF3：生命周期、公共兼容与红绿对照。** `python3 run.py lifecycle --source "$SRC" --negative-source "$OLD" --results "$RESULTS" --suite-sha "$SUITE"`。原失败源的旧句柄 sample/cancel/pending-cancel 三项必须分别精确命中原失败；修正源四臂均不得重现。37实体 × 两种子 × 0/10/100% × 双观察者正/反序 × 27帧，含活体复用/变形/换层、旧任意回调参数和真实出现顺序、3个相互独立的半帧快照世界、5帧 Inside/Outer/Outside/重建，以及真实删除—同槽新代同版本的三条旧句柄误用。327以上条并不等于整个测试通过，以全部比较器为准。
3. **HYF4：全员回放、登记/真实姿态/两观察者。** `python3 run.py fulltrack --source "$SRC" --results "$RESULTS" --suite-sha "$SUITE"`。17,689实体 × 两种子 × 0/10/100% × 两观察者正/反序，每场26帧；逐体核对实际B与可见性、因果输入、成员净变化、真实登记/桶写、BodyDirty和历史变化，与未改十源 r2 对齐；同时核实 L/G 与组合开关确有行为，不能只改计数。
这三项必须用同一冻结源/套件/campaign。每包创建独立不可覆写目录。标准输出与观察计数逐臂另存 <pack>/{R,N,G,L,GL}.{tsv,jsonl}，.err为异常。三份 .pass.json 必须与套件及输出 SHA 可复核；任一阶段异常/无产出/同一语义输出不齐/计数不守恒/负控不被拒 => **不放行**。失败时原目录保留，新测试需建新 campaign。不要手写或复制旧PASS。
## 交付功能回执到云端
同 campaign 的三包结束后，运行 `python3 run.py verify --results "$RESULTS" --suite-sha "$SUITE"`。此入口仅验证已有实物，不编译、不执行候选。禁止凭单个 PASS 文本启动性能。跨机请携带 campaign.json、三个 .pass.json、各包完整 artifact.json、实际 R/N/G/L/GL 的 .tsv/.jsonl/.err、原/新候选以及生命周期负控的 build.log/build.err、三条 redN.{err,log,jsonl}；保留目录层次并计算整个运输 ZIP 的外部 SHA。个别预期空 sidecar 和空错误文件也必须携带。不需要转运 bin 或源码。由云端单人按另行双审的性能包执行，HYF 不跑性能。
