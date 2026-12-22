# 修改范围
- upstream/FishMMO/TimerWheel.cs 未改，固定原始Git blob a263d0aab5125448b72984ec1b4de9f0d4251091；LICENSE原始blob e0e50fc66b80a274019cc49aac43682cb2fe121c。MIT，Copyright (c) 2023 jimdroberts。
- module/LogicalDeadlineWheel.cs：研究用可选手动整数时钟、容量、票据、压限与排序适配。未发布真实AOI状态。
- facade-test、bench、Fancy（两个实验适配/诊断文件）和raw：四库最小源及根许可已全部原样归档至 upstream；三个对照不是运行依赖，不引入Unity、FishNet、系统后台定时器、生产依赖或私有数据。目录位于Experiments，仅研究，不改 Assets/场景/默认。

四库都以最小原始源码及各自根 MIT 许可归档在 upstream/；只引入 Fish 的独立适配，竞争库不作为生产依赖。仓库更新时间、测试 commit 与时间轮文件的实际更新时间见 review/stars-and-dates.json。
