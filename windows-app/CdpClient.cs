using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace QuarkPoolDownloader;

public static class CdpClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static async Task<ClientWebSocket> ConnectAsync(int port, CancellationToken ct)
    {
        string json = await Http.GetStringAsync($"http://127.0.0.1:{port}/json/version", ct);
        var node = JsonNode.Parse(json);
        string? wsUrl = node?["webSocketDebuggerUrl"]?.ToString();
        if (string.IsNullOrEmpty(wsUrl))
            throw new Exception("CDP 未返回 webSocketDebuggerUrl");
        var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(wsUrl), ct);
        return ws;
    }

    private static async Task<JsonObject> CallAsync(ClientWebSocket ws, string method, int id, CancellationToken ct)
    {
        string payload = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = new JsonObject() }.ToJsonString();
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);

        var buf = new byte[65536];
        using var ms = new MemoryStream();
        while (true)
        {
            ms.SetLength(0);
            WebSocketReceiveResult res;
            do
            {
                res = await ws.ReceiveAsync(buf, ct);
                if (res.MessageType == WebSocketMessageType.Close)
                    throw new Exception("CDP WebSocket 已关闭");
                ms.Write(buf, 0, res.Count);
            } while (!res.EndOfMessage);

            string text = Encoding.UTF8.GetString(ms.ToArray());
            var msg = JsonNode.Parse(text)?.AsObject();
            if (msg != null && msg["id"]?.GetValue<int>() == id)
            {
                if (msg["error"] != null)
                    throw new Exception(msg["error"]!.ToJsonString());
                return msg["result"]?.AsObject() ?? new JsonObject();
            }
        }
    }

    public static async Task<string> GetQuarkCookieHeaderAsync(int port, CancellationToken ct = default)
    {
        using var ws = await ConnectAsync(port, ct);
        var res = await CallAsync(ws, "Storage.getCookies", 1, ct);
        var arr = res["cookies"]?.AsArray();
        var list = new List<(string name, string value, bool isRoot, bool isMainDomain)>();
        if (arr != null)
        {
            foreach (var item in arr)
            {
                if (item is not JsonObject c) continue;
                string domain = c["domain"]?.ToString() ?? "";
                if (!domain.Contains("quark", StringComparison.OrdinalIgnoreCase)) continue;
                string name = c["name"]?.ToString() ?? "";
                if (string.IsNullOrEmpty(name)) continue;
                string val = c["value"]?.ToString() ?? "";
                string path = c["path"]?.ToString() ?? "";
                list.Add((name, val, path == "/", domain == ".quark.cn"));
            }
        }
        var best = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in list.OrderBy(x => x.isRoot ? 1 : 0).ThenBy(x => x.isMainDomain ? 1 : 0))
            best[c.name] = c.value;
        return string.Join("; ", best.Select(kv => $"{kv.Key}={kv.Value}"));
    }

    public static async Task CloseBrowserAsync(int port)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var ws = await ConnectAsync(port, cts.Token);
            string payload = new JsonObject { ["id"] = 1, ["method"] = "Browser.close", ["params"] = new JsonObject() }.ToJsonString();
            await ws.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, true, cts.Token);
        }
        catch { }
    }
}
