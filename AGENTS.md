# AOITest 自研代码规范
- 本工程同样遵循全局 Agent C# 及 Unity 规范；开工读取当前版本的 /Users/dl/agent-standards/standards/CSharp.md 与 Unity.md。
- 自研脚本四空格，花括号独占行，控制语句必须用花括号，显式访问级别，私有字段 camelCase，类/方法/属性 PascalCase。类用中文 XML 职责注释；重要方法描述契约。
- 逻辑实体、空间查询、租约和表现职责分离；不改变序列化字段名、GUID、第三方 Vendor/Reference 代码。
- 只改当前模块；保留原始算法和测试语义。完成后运行范围化格式检查/语法检查及真实 Unity 参数回归；如失败或无法运行，明确未通过或未验证，不写已完成。
- 不在已打开的工程上启动第二个 Unity 实例，不限制帧率，不顺带修改 Project3D。

## 本地门禁
在工程根目录执行 `dotnet run --project Tools/CSharpStyleGate -- .`，退出码 0 才表示该有限语法检查通过；不可替代编译、测试及语义评审。不得借 --fix 修改第三方源码或无关文件。
