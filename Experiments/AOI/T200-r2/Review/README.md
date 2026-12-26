# T200 r2 独审材料（云端 .NET 10）
测试对象：10个冻结产品文件；清单本身 SHA256 为 7e3740d2e56877cfc5decddf0a4448e91de1dbe228f8d1a5b823c28765adf1fc。资料不改产品或默认策略，也不是 Unity 实机结论。

## 正确性
在冻结源路径下先校验 Correctness/product.sha256。要求该路径下有 GridStubs.cs 和 Prediction/。用 dotnet run --project Correctness/Check.csproj -c Release -p:Frozen=/absolute/path/to/freeze；或先 build 同参再运行 Check.dll。Case.cs 包含独立边界、单次发布、真实200ms与旧来源双向交接、0/1/2多格及双观察者。r1保留真实失败记录，r2保留原始绿色输出。两层逻辑并不互换：预测越界不登记，真实首次不能证明时按实际成员先判断。

## 性能归因（仅固定200ms客户端）
Performance/official-inputs.sha256 对照独测正式 K 原始8进程共1,920帧；不包含另一输入负载。Python Performance/audit.py <正式raw> Performance/diag 可复算尾帧并核对采样运行的行为。原始全负载从17,689个实体在同一帧真实收到运动承诺开始，合法期限为12个60Hz帧；同一实体每帧仍发布实际坐标。正式读数不取自诊断副本。

Performance/Harness 是独立、非产品构建：在其副本中放入冻结的 Prediction/ 和 GridStubs.cs，再 patch -p1 < probes.patch，dotnet build Audit.csproj -c Release；关闭 DOTNET_TieredCompilation，单核，运行 Audit.dll output.csv N 17689 seed 60 120 probe（seed 0先关后开、seed 1先开后关；probe=0/1）。采样每32实体轮换1个，只在提交首帧计时；0=控制器生成/取命令，1=DomainAPI.Commit整体，2=其中IssuePresentation，3=其中GetActualRectangle，4=其中TimeUnion。层级包括下层，不能相加；diag 的ns只作相对归因。计时扰动和种子差异必须报告，不宣称函数耗时可直接省掉。
