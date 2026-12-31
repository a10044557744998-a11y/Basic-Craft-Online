using System.Security.Cryptography;
using System.Text;

namespace Bco.Core;

/// <summary>
/// 房间号（加入码）。BCO 的房间号是唯一入口，**纯数字**：
///
///   123 456 7890        ← 给玩家看/念的（10 位，默认）
///   BCOV1-1234567890    ← 引擎里的 network_name
///
/// network_secret 不随机存服务端，而是从房间号用 HKDF-SHA256 派生：
/// 同号必同密钥、无号推不出密钥。所以房间号本身就是这把钥匙。
///
/// 长度可在设置里改（8~12 位）。位数越少越好念，被撞号的面也越小：
/// 10 位 = 100 亿种，8 位 = 1 亿种。
/// </summary>
public static class BcoRoomCode
{
    /// <summary>默认位数。</summary>
    public const int DefaultLength = 10;

    /// <summary>允许的最小/最大位数，太短容易被撞，太长没人愿意敲。</summary>
    public const int MinLength = 8;
    public const int MaxLength = 12;

    /// <summary>派生密钥时用的域分隔串。换了它就等于换了一整套房间密码。</summary>
    public const string SecretSalt = "BasicCraftOnline/room-secret/v1";

    /// <summary>生成一个房间号。首位不会是 0，避免被当成数字/丢前导零。</summary>
    public static string Generate(int length = DefaultLength)
    {
        if (length is < MinLength or > MaxLength)
        {
            length = DefaultLength;
        }

        Span<char> chars = stackalloc char[length];

        // 首位 1-9
        chars[0] = (char)('1' + RandomNumberGenerator.GetInt32(9));

        // 其余 0-9
        Span<byte> raw = stackalloc byte[length - 1];
        RandomNumberGenerator.Fill(raw);
        for (var i = 1; i < length; i++)
        {
            chars[i] = (char)('0' + raw[i - 1] % 10);
        }

        return new string(chars);
    }

    /// <summary>
    /// 把玩家输入的随便什么格式洗成标准纯数字码。
    /// 容错：空格、连字符、下划线、粘贴带出来的 BCO/BCOV1 前缀，
    /// 以及手误把数字打成形状相近的字母（O→0、I/L→1、S→5、Z→2、B→8、G→6）。
    /// </summary>
    public static bool TryNormalize(string? input, out string code, out string? error)
    {
        code = "";
        error = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "房间号是空的";
            return false;
        }

        var raw = input.Trim().ToUpperInvariant();

        // 先把分隔符去掉，便于识别前缀
        var compact = new string(raw.Where(c => c is not ('-' or ' ' or '_')).ToArray());
        if (compact.StartsWith("BCOV1", StringComparison.Ordinal))
        {
            compact = compact[5..];
        }
        else if (compact.StartsWith("BCO", StringComparison.Ordinal))
        {
            compact = compact[3..];
        }

        var sb = new StringBuilder(compact.Length);
        foreach (var ch in compact)
        {
            if (ch is >= '0' and <= '9')
            {
                sb.Append(ch);
                continue;
            }

            // 手误映射
            var mapped = ch switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                'Z' => '2',
                'S' => '5',
                'G' => '6',
                'B' => '8',
                _ => '\0'
            };

            if (mapped == '\0')
            {
                error = $"房间号只能是数字，'{ch}' 不是数字";
                return false;
            }

            sb.Append(mapped);
        }

        var digits = sb.ToString();
        if (digits.Length is < MinLength or > MaxLength)
        {
            error = $"房间号应为 {MinLength}~{MaxLength} 位数字，当前识别到 {digits.Length} 位";
            return false;
        }

        code = digits;
        return true;
    }

    public static string Normalize(string input)
    {
        if (!TryNormalize(input, out var code, out var error))
        {
            throw new BcoException(error ?? "房间号非法");
        }
        return code;
    }

    /// <summary>给玩家看的格式：10 位分两段，念起来不打结。8 位分 4-4，12 位分 4-4-4。</summary>
    public static string ToDisplay(string code)
    {
        return code.Length switch
        {
            8 => $"{code[..4]} {code[4..]}",
            10 => $"{code[..5]} {code[5..]}",
            12 => $"{code[..4]} {code[4..8]} {code[8..]}",
            _ => code
        };
    }

    /// <summary>引擎里的网络名。BCOV1- 是协议世代前缀，和 PCL Link、Terracotta 等完全隔离。</summary>
    public static string ToNetworkName(string code, BcoSettings settings) =>
        settings.NetworkPrefix + code;

    /// <summary>由房间号派生网络密钥（43 字符 Base64Url），跨平台、跨语言可复现。</summary>
    public static string DeriveSecret(string code)
    {
        var ikm = Encoding.UTF8.GetBytes("BCO|" + code);
        var salt = Encoding.UTF8.GetBytes(SecretSalt);
        var info = Encoding.UTF8.GetBytes("bco-network-secret");
        var derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, info);
        return Convert.ToBase64String(derived).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
