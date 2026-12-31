using System.Text;

namespace Bco.Core;

public enum BcoLogLevel
{
    Debug,
    Info,
    Warn,
    Error
}

/// <summary>
/// 极简日志：写 logs/bco-YYYYMMDD.log，同时把消息抛给订阅者（CLI 控制台/启动器 UI）。
/// 引擎自己的 stdout/stderr 也走这里落盘，方便出问题时只看一个文件。
/// </summary>
public static class BcoLog
{
    private static readonly object Gate = new();
    private static readonly List<Action<BcoLogLevel, string>> Sinks = new();

    public static event Action<BcoLogLevel, string>? OnLog;

    public static BcoLogLevel MinLevel { get; set; } = BcoLogLevel.Info;

    public static void Debug(string message) => Write(BcoLogLevel.Debug, message);
    public static void Info(string message) => Write(BcoLogLevel.Info, message);
    public static void Warn(string message) => Write(BcoLogLevel.Warn, message);
    public static void Error(string message) => Write(BcoLogLevel.Error, message);

    public static void Write(BcoLogLevel level, string message)
    {
        if (level < MinLevel && level != BcoLogLevel.Error)
        {
            return;
        }

        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{level.ToString().ToUpperInvariant()}] {message}";
        lock (Gate)
        {
            try
            {
                var file = Path.Combine(BcoPaths.LogsDir, $"bco-{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // 日志写不进去也不能把主流程带崩
            }
        }

        try
        {
            OnLog?.Invoke(level, message);
        }
        catch
        {
            // 订阅者异常同样忽略
        }
    }

    public static string LogFilePath => Path.Combine(BcoPaths.LogsDir, $"bco-{DateTime.Now:yyyyMMdd}.log");
}
