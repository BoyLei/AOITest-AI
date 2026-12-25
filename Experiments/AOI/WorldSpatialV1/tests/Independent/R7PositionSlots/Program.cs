using System;

/// <summary>只运行隔离的位置命令等价与分配检查。真实晚故障需要向所有依赖项目传入 C2_ATOMIC_TEST。</summary>
internal static class Program
{
    private static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "allocation")
        {
            AllocationCase.Run();
            return;
        }
        if (args.Length != 1 || args[0] != "mixed")
        {
            throw new ArgumentException("Expected mixed or allocation");
        }
        PairCases.Run();
        LateCase.Run();
    }
}
