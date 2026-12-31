using System.Runtime.InteropServices;

namespace Bco.Core;

/// <summary>
/// 路径解析。原则：绿色便携优先 —— 数据放在 exe 同级的 data 目录，
/// 这样整个 BCO 目录可以直接拷到 U 盘或别的机器继续用。
/// 顺序：BCO_HOME 环境变量 → exe 同级 data（可写时）→ 用户配置目录。
/// </summary>
public static class BcoPaths
{
    public static bool IsWindows { get; } = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
    public static bool IsLinux { get; } = RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
    public static bool IsMacOS { get; } = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

    public static string AppDir { get; } = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    public static string Home { get; } = ResolveHome();

    public static string LogsDir => Ensure(Path.Combine(Home, "logs"));
    public static string ConfigFile => Path.Combine(Home, "bco.json");
    public static string SessionFile => Path.Combine(Home, "session.json");
    public static string ApiTokenFile => Path.Combine(Home, "api.token");
    public static string ApiEndpointFile => Path.Combine(Home, "api.endpoint");
    public static string MachineIdFile => Path.Combine(Home, "machine.id");

    public static string EngineRoot => ResolveEngineRoot();

    /// <summary>当前平台的运行时标识，对应 engine/ 下的子目录名。</summary>
    public static string Rid { get; } = ResolveRid();

    public static string EngineDir => Path.Combine(EngineRoot, Rid);

    public static string CoreExe => Path.Combine(EngineDir, IsWindows ? "easytier-core.exe" : "easytier-core");
    public static string CliExe => Path.Combine(EngineDir, IsWindows ? "easytier-cli.exe" : "easytier-cli");

    /// <summary>引擎是否已就位（只判断两个可执行文件存在）。</summary>
    public static bool EngineInstalled => File.Exists(CoreExe) && File.Exists(CliExe);

    private static string ResolveHome()
    {
        var env = Environment.GetEnvironmentVariable("BCO_HOME");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return Ensure(Path.GetFullPath(env));
        }

        var portable = Path.Combine(AppDir, "data");
        try
        {
            var probe = Ensure(portable);
            var test = Path.Combine(probe, ".write-test");
            File.WriteAllText(test, "bco");
            File.Delete(test);
            return probe;
        }
        catch
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root))
            {
                root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            return Ensure(Path.Combine(root, "BCO"));
        }
    }

    private static string ResolveEngineRoot()
    {
        var env = Environment.GetEnvironmentVariable("BCO_ENGINE_ROOT");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return Path.GetFullPath(env);
        }

        // 依次往上找 engine 目录：dist 里 exe 与 engine 同级，开发时在 bin/... 下。
        var dir = new DirectoryInfo(AppDir);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "engine");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(AppDir, "engine");
    }

    private static string ResolveRid()
    {
        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => "x64"
        };

        if (IsWindows) return "win-" + arch;
        if (IsLinux) return "linux-" + arch;
        // 注意：.NET 的运行时标识是 osx-*，不是 macos-*，这里必须对齐，
        // 否则 dotnet publish -r 会报 NETSDK1083。
        if (IsMacOS) return "osx-" + arch;
        return "unknown-" + arch;
    }

    public static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
