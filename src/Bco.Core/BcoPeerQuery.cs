using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bco.Core;

/// <summary>
/// 房间成员查询。直接读引擎 CLI 的 JSON，字段做宽松匹配：
/// 引擎换版本时字段名可能微调，这里多给几个候选名，宁可漏字段也不崩。
/// </summary>
public static class BcoPeerQuery
{
    public static async Task<IReadOnlyList<BcoPeer>> QueryAsync(int rpcPort, CancellationToken ct = default)
    {
        if (rpcPort == 0 || !File.Exists(BcoPaths.CliExe))
        {
            return [];
        }

        var psi = new ProcessStartInfo
        {
            FileName = BcoPaths.CliExe,
            WorkingDirectory = BcoPaths.EngineDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in new[] { "--rpc-portal", $"127.0.0.1:{rpcPort}", "-o", "json", "peer", "list" })
        {
            psi.ArgumentList.Add(a);
        }

        try
        {
            using var p = Process.Start(psi);
            if (p is null) return [];
            var stdout = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            return Parse(stdout);
        }
        catch (Exception ex)
        {
            BcoLog.Warn($"查询房间成员失败：{ex.Message}");
            return [];
        }
    }

    public static IReadOnlyList<BcoPeer> Parse(string json)
    {
        var peers = new List<BcoPeer>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return peers;
        }

        try
        {
            var node = JsonNode.Parse(json);
            var array = node switch
            {
                JsonArray a => a,
                JsonObject o when o.TryGetPropertyValue("peers", out var inner) => inner as JsonArray,
                _ => null
            };

            if (array is null)
            {
                return peers;
            }

            foreach (var item in array)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }

                peers.Add(new BcoPeer
                {
                    Ip = GetString(obj, "ipv4", "ip", "ipv4_addr"),
                    Hostname = GetString(obj, "hostname", "name"),
                    PeerId = GetString(obj, "peer_id", "id"),
                    Protocol = GetString(obj, "tunnel_proto", "tunnel", "protocol", "conn_type"),
                    LatencyMs = GetNumber(obj, "latency_ms", "lat_ms", "cost", "latency"),
                    LossRate = GetNumber(obj, "loss_rate", "loss"),
                    Route = GetString(obj, "route", "next_hop_hostname", "proxy_cidrs")
                });
            }
        }
        catch (Exception ex)
        {
            BcoLog.Debug($"解析成员列表失败：{ex.Message}");
        }

        return peers;
    }

    private static string? GetString(JsonObject obj, params string[] names)
    {
        foreach (var n in names)
        {
            if (!obj.TryGetPropertyValue(n, out var v) || v is not JsonValue val)
            {
                continue;
            }

            try
            {
                return val.GetValueKind() == JsonValueKind.String
                    ? val.GetValue<string>()
                    : val.ToJsonString();
            }
            catch
            {
                // 类型不符就跳过
            }
        }
        return null;
    }

    private static double? GetNumber(JsonObject obj, params string[] names)
    {
        foreach (var n in names)
        {
            if (!obj.TryGetPropertyValue(n, out var v) || v is not JsonValue val)
            {
                continue;
            }

            try
            {
                if (val.GetValueKind() == JsonValueKind.Number)
                {
                    return val.GetValue<double>();
                }
                if (val.GetValueKind() == JsonValueKind.String &&
                    double.TryParse(val.GetValue<string>(), out var parsed))
                {
                    return parsed;
                }
            }
            catch
            {
                // 类型不符就跳过
            }
        }
        return null;
    }
}
