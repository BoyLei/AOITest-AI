# Growth C07 独测行为（纯真实A12）
Growth V2 b379d96889b0ba6bebde65b7db3645841f50a84b07d3f7cc72839cac1ab910c8; base45035c74a6aa28996a718a7c016b39167103384d; candidate a61fef01f7b760ae83d91c1b25c73388f20bb9a3816b5574a098fb407f713b3a. 仅真实A12+Fish，不涉及宿主C08或性能/GC。
- Cold hint64：构造实际逻辑字典与两个List预留，deliveryScratch固定32；连续两组各50真实预约(10立即、40真正物理票)，其中新一代复用同sparse slot，检查实际容器容量、固定数组地址、真实轮身份和容量不变；精确领取，重复不交付。
- Sparse hint2：累计31个分散超大slot（近int.MaxValue）通过公开Cancel无记录/Park/Arm+Cancel首次水位，非max或当前live计数；同一slot更高generation反复重签不新增distinct；低代/外世界/非法输入不污染。再同时创建19立即预约>hint，水位随distinct增加、物理票数0/物理容量不变，完整逻辑领取一次。
- Backlog hint3：38旧到期（33物理+5立即）短buffer拒且不写留存，随后89实际未来票且均未到期，调用Drain前后没有新交付/没有增加ready条目，独立要求ready提前预留>=旧38+全部89=127、scratch>=89；仅按当前预约数或List.Add自动增长均不能过。再将其中6改为立即，短buffer仍拒保留44、其余83物理未来到期后127全部未领，实际固定32分批确保无遗漏；完整跨度返回真实127元组与正确总数/时刻，尾部哨兵不写，复领为空。预留后一系列容量实际稳定不等同0B。另验证旧首次短缓冲输出元素逐项未改，实际owner数/appointmentCount和readyCount前后真实；保持原轮和适配器对象同一。
- 测试仅反射读取真实集合及容量（Dictionary.EnsureCapacity(0)仅查询已分配容量不增长），不写内部状态/产品源码，不伪造轮、票、任务或hook。保留同源原基线真实负控。
