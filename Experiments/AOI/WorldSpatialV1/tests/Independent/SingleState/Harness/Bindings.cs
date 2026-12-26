using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Independent.SingleState
{
    /// <summary>只在独立进程退出时记录实际装入的程序集，避免以目录内的文件代替实际绑定。</summary>
    internal static class Bindings
    {
        [ModuleInitializer]
        internal static void Register()
        {
            string path = Environment.GetEnvironmentVariable("SINGLE_STATE_BINDINGS") ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(path))
            {
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Save(path);
            }
        }

        private static void Save(string path)
        {
            Assembly[] actual = AppDomain.CurrentDomain.GetAssemblies();
            var modules = actual.Where(a => !a.IsDynamic && a.Location.Length != 0 &&
                (a == Assembly.GetEntryAssembly() || a.GetName().Name!.StartsWith("WorldSpatial", StringComparison.Ordinal)
                    || Path.GetDirectoryName(a.Location) == Path.GetDirectoryName(Assembly.GetEntryAssembly()!.Location)))
                .OrderBy(a => a.FullName, StringComparer.Ordinal)
                .Select(a => new
                {
                    a.FullName, a.Location, a.ManifestModule.ModuleVersionId,
                    Sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(a.Location))),
                    FileVersion = FileVersionInfo.GetVersionInfo(a.Location).FileVersion
                })
                .ToArray();
            using FileStream output = new FileStream(path, FileMode.CreateNew);
            JsonSerializer.Serialize(output, new
            {
                Environment.ProcessId,
                Environment.Version,
                RuntimeInformation.FrameworkDescription,
                RuntimeInformation.OSDescription,
                Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                Modules = modules
            });
        }
    }
}
