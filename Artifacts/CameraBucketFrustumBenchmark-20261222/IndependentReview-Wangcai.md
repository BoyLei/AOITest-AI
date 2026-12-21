# 旺财｜粗/精相机视锥独立证据审计
2026-12-22，Mac；RunID 20261221T160606272Z。Unity 2022.3.62f3c1 Apple M1 Pro Built-in PlayMode，640×360真实离屏 Camera.Render，静态实体，三渲染方式粗/精各一组，20热身+120采样。仅只读原始结果和源码；未重开Unity、未修改源。
- 6/6组、720唯一采样；SuiteStatus明确 restored EditMode，0跳过；不混其他失败或测试版本。
- 120个逐tick的SharedHash在全部粗/精模式、三renderer完全相同；hash涵盖Inside/Preview/Desired实体和Active租约ID/slot。12项共享计数/哈希一致，授权数量同模式一致、精判授权数量与独立exact oracle一致、粗判授权≥精判，逐帧租约守恒及128新建预算正确。真实实体ID列表/相机坐标未单独导出，外部不能独立重造hash或完整重跑轨迹；源码Pose按相同tick固定，Unity运行时共享hash校验覆盖热身。
- 粗模式plane_tests=0且planes_ms=0；精模式plane_tests=Inside.Count，所有样本精判耗时>0。两者皆执行计时区间外的exact oracle，不能称粗模式完全没有任何GeometryUtility调用，只是被测粗授权链不做额外平面测试。
- 132指标组 count/mean/min/max/p50/p95/p99、top5/bottom5及样本tick重新计算通过；CPU stage等于pose+bucket+lease+planes+authorize+publish，未把Camera.Render wall加进CPU stage。Camera.Render wall仅CPU调用墙钟，不是独立GPU计时/帧率；GC校准False，全部NA。
- PNG标准库独立解码：校验18个文件CRC、RGB8 640×360数据、逐像素 r/g/b>220 真实计数，全部与Pixels.csv一致；tick 0/59/119各六个文件SHA完全相同，3种唯一图像。此结果证明三采样姿态最终像素一致，但画面由Unity正常裁剪也可解释，不能以像素衡量授权实体数量/GPU负载；不声称18张互异画面或所有120帧逐像素等价。

## 性能表（均值/P95/P99，ms）

| renderer | precise | CPU stage | Camera.Render wall | bucket | planes | publish | mean authorized | mean plane tests |
|---|---|---|---|---|---|---|---:|---:|
| Unity GameObject | 0 | 6.799/8.436/9.132 | 1.273/1.639/2.866 | 5.414/6.602/7.133 | 0.000/0.000/0.000 | 0.816/0.941/1.309 | 3998.3 | 0.0 |
| Unity GameObject | 1 | 8.566/11.499/12.262 | 1.385/2.132/3.925 | 5.542/7.178/7.894 | 1.585/1.945/2.833 | 0.783/1.044/1.171 | 2296.0 | 9744.2 |
| GPU DrawInstanced (indirect) | 0 | 6.982/13.266/16.385 | 0.199/0.254/0.364 | 6.716/12.857/15.609 | 0.000/0.000/0.000 | 0.088/0.117/0.217 | 3998.3 | 0.0 |
| GPU DrawInstanced (indirect) | 1 | 7.437/9.419/13.473 | 0.195/0.256/0.286 | 5.612/7.374/11.914 | 1.552/2.046/2.442 | 0.093/0.115/0.135 | 2296.0 | 9744.2 |
| Persistent mesh (pooled DrawMesh equivalent) | 0 | 6.861/11.848/15.014 | 0.229/0.303/0.676 | 6.580/11.115/13.759 | 0.000/0.000/0.000 | 0.088/0.162/0.223 | 3998.3 | 0.0 |
| Persistent mesh (pooled DrawMesh equivalent) | 1 | 7.525/9.902/13.373 | 0.222/0.268/0.461 | 5.644/7.254/10.905 | 1.596/2.004/2.831 | 0.098/0.110/0.135 | 2296.0 | 9744.2 |

## 文件SHA-256
- Status.txt: ef9d38be7fdff630899e247a813b1f1899a7efaec866a705dffb36ccdb962ce1
- SuiteStatus.txt: 8e045cdf9b0a6d20d5a1d7dbd65180aaef05c5b91b8272fd184837eee6620ed0
- RefreshStatus.txt: f2dea0777ddc40f12b7bd8b2bf3005cac484c67cf85d7e3b3c485f7bc65a6bb2
- Samples.csv: aff3e7b51c2a2e67968bcc733efaaef059017ab877ca28cfc0b851edf4758098
- Summary.txt: 580ef2a7d4fac076f484c7b523023fb11b98c60b6967a5a370e473d8a527883e
- Pixels.csv: 3ae0c465efd7cd2e7b7f6fbb48fc36c678d70841b1c04f3186774e049f4a8c04
- Renderer-0-Precise-0-Tick-0.png: 2dc6413dbd68d01fbd3df713e98efeca8b95087154604047c06cdb39fdf63912
- Renderer-0-Precise-0-Tick-119.png: 993151342528b5e85db83abe76aabfb8f8534814ebdfc109c293046a8627b4f8
- Renderer-0-Precise-0-Tick-59.png: f249f6c5b5b18d6276a8056358dbb6d6479b3b2d9291f26e5b6dd7135cb7ce92
- Renderer-0-Precise-1-Tick-0.png: 2dc6413dbd68d01fbd3df713e98efeca8b95087154604047c06cdb39fdf63912
- Renderer-0-Precise-1-Tick-119.png: 993151342528b5e85db83abe76aabfb8f8534814ebdfc109c293046a8627b4f8
- Renderer-0-Precise-1-Tick-59.png: f249f6c5b5b18d6276a8056358dbb6d6479b3b2d9291f26e5b6dd7135cb7ce92
- Renderer-1-Precise-0-Tick-0.png: 2dc6413dbd68d01fbd3df713e98efeca8b95087154604047c06cdb39fdf63912
- Renderer-1-Precise-0-Tick-119.png: 993151342528b5e85db83abe76aabfb8f8534814ebdfc109c293046a8627b4f8
- Renderer-1-Precise-0-Tick-59.png: f249f6c5b5b18d6276a8056358dbb6d6479b3b2d9291f26e5b6dd7135cb7ce92
- Renderer-1-Precise-1-Tick-0.png: 2dc6413dbd68d01fbd3df713e98efeca8b95087154604047c06cdb39fdf63912
- Renderer-1-Precise-1-Tick-119.png: 993151342528b5e85db83abe76aabfb8f8534814ebdfc109c293046a8627b4f8
- Renderer-1-Precise-1-Tick-59.png: f249f6c5b5b18d6276a8056358dbb6d6479b3b2d9291f26e5b6dd7135cb7ce92
- Renderer-2-Precise-0-Tick-0.png: 2dc6413dbd68d01fbd3df713e98efeca8b95087154604047c06cdb39fdf63912
- Renderer-2-Precise-0-Tick-119.png: 993151342528b5e85db83abe76aabfb8f8534814ebdfc109c293046a8627b4f8
- Renderer-2-Precise-0-Tick-59.png: f249f6c5b5b18d6276a8056358dbb6d6479b3b2d9291f26e5b6dd7135cb7ce92
- Renderer-2-Precise-1-Tick-0.png: 2dc6413dbd68d01fbd3df713e98efeca8b95087154604047c06cdb39fdf63912
- Renderer-2-Precise-1-Tick-119.png: 993151342528b5e85db83abe76aabfb8f8534814ebdfc109c293046a8627b4f8
- Renderer-2-Precise-1-Tick-59.png: f249f6c5b5b18d6276a8056358dbb6d6479b3b2d9291f26e5b6dd7135cb7ce92
