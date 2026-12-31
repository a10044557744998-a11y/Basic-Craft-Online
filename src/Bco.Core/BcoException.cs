namespace Bco.Core;

/// <summary>
/// BCO 对外统一异常。所有可预期的失败（房间号非法、引擎缺失、端口占用等）
/// 都抛这个类型，启动器只需捕获它并读 Message。
/// </summary>
public sealed class BcoException : Exception
{
    public BcoException(string message) : base(message) { }
    public BcoException(string message, Exception inner) : base(message, inner) { }
}
