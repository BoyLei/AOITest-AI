# T200 r2 独立验收证据
云Linux .NET 10，同机单核同程序集开/关，均非Mac Unity或生产客户端。冻结源清单 SHA 7e3740d2e56877cfc5decddf0a4448e91de1dbe228f8d1a5b823c28765adf1fc。按原约及A1双审；所有对照同轨。每臂每路2种子×两镜像×240帧=960帧；60帧预热，固定核，TieredCompilation=0；500实体另列。控制器首帧生成真实指令、计划提交、每帧应用与双观察者进计时；K独立真值枚举不进计时。U为原50ms输入，绝不拼接未来；两路不直接比较绝对值。
- trace/r2.log和r2-off-handoff.log 共56组5,256项零失败。初版旧50ms迟到夺权、双写3个红例；r1负向恰触提前加桶，7个红例；r2全转绿。negative min==0仍在原G，min<0才加；正向max==8已属右格。多格：普通内部横穿零登记，压力96m/s的P覆盖0–3，真实 f5触2才登记2、f10触3才登记3；迟到f12实际到3不登记途经的2。均核两观察者、真实B及正式成员。旧红证据和r1非验收运行隔离在artifacts。
- K 共16,981,440个真实发布，15,181,848次免几何（89.40%）。新旧两类物理实体队列共 16,981,440→16,981,440；不能将标准空间队列减少误作完全不排队。全量均值、P95、4组配对及正常/签发分层见后文；未带来稳定收益的场景不要开。
- 复核：编译trace/Check.csproj与performance/Long.csproj及Short.csproj（Candidate为归档frozen-r2绝对路径；BenchFlags=REUSE%3BGROW），输出performance/bin/known、unknown；Check.dll N与Check.dll O handoff。performance/run.py以相邻.r8-sdk运行；analyze.py逐帧校对，生成timing/paired/work/stages.csv。重放放新目录，不覆盖原证据。reference/保留冻结v3.2、原契约、A1和U的11项历史计数。

# 客户端真实200ms控制器与旧50ms插值的独立对照
同Linux .NET10同程序集；策略O=v3.2桶内扩A+同一控制器入口；N=T200实验。K生产指令定时生成受控真实路径，所有产品臂均接收同一指令并承担传递、发布、查询成本，独立真值不回供；U不提供此种计划，保留原20/60Hz输入。控制组不混算，结果不是Unity实机。

## K：当前时刻真正拥有未来200ms客户端路径
- all 每臂960帧：平均 11.7878→5.6229ms（-52.30%）；P95 20.2671→14.9982ms（-26.00%）。
- commit 每臂80帧：平均 20.4899→16.1296ms（-21.28%）；P95 26.3051→21.7711ms（-17.24%）。
- ordinary 每臂880帧：平均 10.9967→4.6678ms（-57.55%）；P95 14.2852→6.7495ms（-52.75%）。
- no-commit-3rd 每臂240帧：平均 11.0270→4.6911ms（-57.46%）；P95 14.2852→6.9425ms（-51.40%）。
- seed0 镜像0平均 10.8294→5.3223ms（-50.85%），P95 18.7057→14.4122ms。
- seed0 镜像1平均 12.5720→5.7713ms（-54.09%），P95 21.5113→14.7987ms。
- seed1 镜像0平均 11.7475→4.8516ms（-58.70%），P95 20.5159→13.5642ms。
- seed1 镜像1平均 12.0024→6.5464ms（-45.46%），P95 19.4534→17.1443ms。
- TotalT200PlanBuilds：0→1,415,120
- TotalT200InA：0→445,666
- TotalT200GrowFull：0→897,582
- TotalT200Prefix：0→66,292
- TotalT200Fallbacks：0→5,580
- TotalT200Skips：0→15,181,848
- TotalT200SignedFrames：0→16,591,388
- TotalT200Due：0→1,407,870
- TotalT200DueFull：0→1,341,302
- TotalT200DuePrefix：0→66,568
- TotalT200Revokes：0→0
- TotalT200ActualChecks：0→1,407,870
- TotalT200IssueContains：0→4,067,722
- TotalT200IssueRange：0→2,719,166
- TotalT200MemberChecks：0→3,521,022
- TotalT200MetaGrowth：0→962,512
- TotalT200DueActualMetaGrowth：0→34
- TotalT200BodyQueues：0→16,589,718
- TotalActualBodyWrites：16,981,440→16,981,440
- TotalSpatialEnqueues：16,981,440→391,722
- TotalSpatialReindexes：93,780→72,148
- TotalDualAreaChecks：15,588,222→320,618
- TotalDualActualFormalChecks：1,691,814→71,104
- adds：102,004→97,534
- removes：62,826→50,788
- main_extra：304,338→307,228
- remote_extra：391,426→395,718
- main_truth：259,382→259,382
- remote_truth：177,222→177,222
- begin_ms均值 0.0949→0.0873ms。
- samples_ms均值 5.7924→1.9732ms。
- command_ms均值 0.4109→0.8592ms。
- flush_ms均值 5.1229→2.4030ms。
- seal_ms均值 0.0010→0.0006ms。
- query_ms均值 0.3658→0.2997ms。
计划首帧签发成本与11个普通发布分列；SignedFrames是批准的区间长度之和，不代替真正执行的Skips。TotalT200BodyQueues为新路径自己的发布队列，不得将TotalSpatialEnqueues下降误解为完全未入队。
配对敏感性：轮流拿掉一整个镜像对，仅作波动检查，均值差范围 -54.64%～-50.17%；正式保留全部轮次。

## U：逐次收到50ms段，不预知其后
- all 每臂960帧：平均 9.5348→9.7981ms（+2.76%）；P95 16.0106→16.0736ms（+0.39%）。
- sync 每臂320帧：平均 13.3582→14.0053ms（+4.84%）；P95 17.5631→18.4000ms（+4.77%）。
- ordinary 每臂640帧：平均 7.6231→7.6945ms（+0.94%）；P95 9.9063→9.8384ms（-0.69%）。
- seed0 镜像0平均 9.7299→9.9414ms（+2.17%），P95 16.5819→16.9310ms。
- seed0 镜像1平均 9.1057→9.4552ms（+3.84%），P95 14.9643→15.5630ms。
- seed1 镜像0平均 9.3425→9.7156ms（+3.99%），P95 15.8354→15.9822ms。
- seed1 镜像1平均 9.9611→10.0802ms（+1.19%），P95 16.5361→16.4300ms。
- TotalT200PlanBuilds：0→0
- TotalT200InA：0→0
- TotalT200GrowFull：0→0
- TotalT200Prefix：0→0
- TotalT200Fallbacks：0→0
- TotalT200Skips：0→0
- TotalT200SignedFrames：0→0
- TotalT200Due：0→0
- TotalT200DueFull：0→0
- TotalT200DuePrefix：0→0
- TotalT200Revokes：0→0
- TotalT200ActualChecks：0→0
- TotalT200IssueContains：0→0
- TotalT200IssueRange：0→0
- TotalT200MemberChecks：0→0
- TotalT200MetaGrowth：0→0
- TotalT200DueActualMetaGrowth：0→0
- TotalT200BodyQueues：0→0
- TotalActualBodyWrites：15,439,582→15,439,582
- TotalSpatialEnqueues：1,493,658→1,493,658
- TotalSpatialReindexes：259,198→259,198
- TotalDualAreaChecks：14,099,000→14,099,000
- TotalDualActualFormalChecks：1,510,048→1,510,048
- bucket_add：165,784→165,784
- bucket_remove：157,214→157,214
- main_extra：282,402→282,402
- remote_extra：361,420→361,420
- main_truth：256,196→256,196
- remote_truth：173,302→173,302
- begin_ms均值 0.1133→0.1186ms。
- queue_ms均值 3.6625→3.6948ms。
- flush_ms均值 5.3826→5.5832ms。
- seal_ms均值 0.0006→0.0005ms。
- observer_ms均值 0.3758→0.4010ms。
配对敏感性：轮流拿掉一整个镜像对，仅作波动检查，均值差范围 +2.36%～+3.31%；正式保留全部轮次。
U输入和正式v3.2历史O的11项计数逐项复核，无替换轨迹。两组本轮均按每帧两个独立观察者、全实体实际B与精确ID检查；K粗候选允许保守增加，U两臂还额外检查粗集合摘要与计数逐帧一致。
