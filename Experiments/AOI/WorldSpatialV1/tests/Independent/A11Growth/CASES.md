# Growth V2 · C00 独立工具及静态验收规范

仅 C00；锁定批准计划 SHA，拒绝非 Fish、错误产品或独测 SHA、未知卡、无断言与尚未接线的卡。**不构造任何 provider，不编译运行产品，不表示 C01–C11/D01–D03 已实现。** 当前源仍包含历史 Reference 编译链接，只允许 C00 读取/确认原始绑定；活动路径删除由 D02/D01/D03 实施。本工具不得冒充该三个卡的验收。

最短链：

    参数/编译标记 -> 实际 plan SHA -> PRODUCT/SUITE.sha256 和逐叶文件/文件集 ->
    确认唯一 Fish 目标 + C00 静态契约/原始历史 -> 非空断言汇总
    其他已知 card -> BLOCKED(exit 2), 任何门禁失败 -> REJECTED(exit 1)

常规入口（从 WorldSpatialV1 根，输出目录须已存在且文件不存在）：

    dotnet run --project tests/Independent/A11Growth/Independent.csproj -c Release -p:DefineConstants=AOI_GROWTH_TEST -- --card C00 --provider fish --mode positive --plan-file <approved-local-plan-path> --product-sha <sha256(PRODUCT.sha256)> --suite-sha <sha256(SUITE.sha256)> --output <new.jsonl>

--world-root 可明确指定世界工程根，默认当前目录。两个 SHA 必须由冻结交接给出，不能通过运行中自动认领。实际计划文件可位于本机外部 Jobs，不记入仓库路径。PRODUCT 清单仅指明本基线中 WorldSpatialV1 非 tests/SelfTest/evidence/bin/obj/Probe 的源和项目/构建清单（包含现行驱动与 A22 源，仅哈希，不执行），外加 M1 历史合同/Research 源与 Fish 固定原文件/lock；不是整个仓库或最终编译二进制的声明。SUITE 清单列所有本工具源、规范、静态 JSON 与历史保留文件。冻结后增删修改任一被绑定叶或源文件集必须重冻并由协调人/独立复审确认。以 dotnet run 从源构建，当前 C00 不打包旧可执行文件替代新源码。

C00 退出口径：
- 0: 仅 C00 的真实静态工具断言全部满足，且断言数大于零。本文的产品和其它卡状态都是未接线。
- 1: 解析、编译标记、provider、计划、SHA、路径、叶或文件集不匹配、未知卡、无断言或实际断言错误；机器可读 exact reason。故障负控不得用崩溃代替命中。
- 2: 已知 C01–C11/D01–D03 但真实产品接口尚未接入独测入口。无断言且 BLOCKED，绝非 PASS。
- C00 仅支持 --mode negative --fault empty-assertions，调用同一结果门而使断言列表为空验证其必然拒绝。其它错误直接经真实 CLI 参数触发，不实现虚拟 provider 或伪造产品指针。
- 守护器预防错误冻结，不是恶意本地修改者的安全边界。文件/清单期望指纹由独立交接确认；不允许通过修改冻结 manifest 或重新计算 SHA 自行发布。

## 后续 C04/C11（尚未运行）的八组规模静态规格

由 scale-cases.json 固定 17,689/50,000/100,000/200,000 × same/spread。每组从真实 Fish cap2、spokes256、tick0 起，按 owner=0..N-1、generation=1 顺序实际签 N 张未来票。q=floor(N/4)。第一 q 个 owner 全部取消；随后 q 个互不重叠 owner 各重约一次（same 模式同 due、spread 模式 due+13），都必须保留真实 ticket 进行复核。所有原始取消/被替换的 receipt 不得交付或误消有效票。真实 provider 必须仍 Fish。

same: initialDue=100。spread: initialDue=100+floorMod(owner*31+20261224,997)，使用 long 非负整数算术。schedule 按 owner 升序，cancel 同序，重约同序；旧有效票按最初签发序号、重约的新票按实际命令成功顺序计算期望。自独立数据表记录每 owner 的当前真实 receipt、due、预期成功入队顺序后，在所有真实到期 tick 逐一 AdvanceTo；通过长度17的接收缓冲 DrainDue，直到 moreDue=false，再前进，且不得超过计划截止漏发。可验 N 个初签、q 次取消、q 次重约、恰 N-q 个最终交付，按 (due,成功入队顺序) 排序、全部当前真实 receipt 一致、无重复/漏项、末态空。旧票错误、短缓冲、增长过界、原票无改仍可取消等保留其它小例及 C04/C05 负控。每档/分布独立 P-C04.scale.N.mode 回执，8 组缺一不可 C11。静态门禁只验证这些已冻结输入/算术，不执行任何定时器，不测时间或 GC。

## T04 历史保留

history/T04-atomic-v1.jsonl 和 history/T04-atomic-v2.jsonl 为阿贵既有独立两端原始日志的逐字节归档（28/10 与 30/10）。两版保留 ref/fish 各五个真实产品失败：failedVersionStable、failedClockStable、failedPoseStable、failedTicketStable、failedReadStable。历史 Reference 仅为已发生证据；不调用、不运行它。当前生产修复须用实际 Fish 重测相同五状态、故障真实触发及同刻真实旧票一次；C00 不宣称 T04 已修。C04规模通过也不能替代 C10/T04。历史负控及旧证据原文件不改。

## 责任分界

- D02/D01/D03：删活动另一个 provider/备用切换与旧活驱动；冻结历史和旧事件，旧值不静默映射。
- Growth尚未实现的卡全部由协调人分派给非本工具作者；独立执行器需按真实相应 API 接入 P/N 子断言。绑定新实现须重新校验并独立回执，此处仅 C00 允许 PASS。
