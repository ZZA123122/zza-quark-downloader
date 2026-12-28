using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace QuarkPoolDownloader;

public class QuarkException : Exception
{
    public int? Code { get; }
    public int? Status { get; }
    public QuarkException(string message, int? code = null, int? status = null) : base(message)
    {
        Code = code;
        Status = status;
    }
}

public class AccountRecord
{
    public string id { get; set; } = "";
    public string nickname { get; set; } = "";
    public string cookie { get; set; } = "";
    public string status { get; set; } = "ok";
    public long created { get; set; }
    public long last_check { get; set; }
}

public class ShareFileItem
{
    public string Fid { get; set; } = "";
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public bool IsDir { get; set; }
    public string ShareFidToken { get; set; } = "";
}

public class DownloadLinkInfo
{
    public string Url { get; set; } = "";
    public string Fid { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
}

public static class QuarkApi
{
    public const string BaseUrl = "https://drive-pc.quark.cn";
    public const string ApiUa =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "quark-cloud-drive/2.5.20 Chrome/100.0.4896.160 Electron/18.3.5.12-a038f7b798 " +
        "Safari/537.36 Channel/pckk_other_ch";
    public const string WebUa =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";
    public const string ClientUa =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "Chrome/130.0.0.0 Safari/537.36 QuarkPC/6.9.7.761 QuarkCloudDrivePC/6.9.7.761 " +
        "quark-cloud-drive/2.5.40";
    public const string AccelUrl =
        "https://drive-social-api.quark.cn/1/clouddrive/chat/conv/file/acquire_dl_token" +
        "?pr=ucpro&fr=pc&sys=win32&ve=6.9.7.761&fr=win&la=zh-CN&ch=pckk%40product_guanwan";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private static (long dt, long ms) Now()
    {
        long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return (ms % 9900 + 100, ms);
    }

    public static (string pwdId, string pwd) ParseShareUrl(string input, string passcode = "")
    {
        string text = (input ?? "").Trim();
        var mUrl = Regex.Match(text, @"https?://[^\s<>""'）】\]，。]+");
        string target = mUrl.Success ? mUrl.Value : text;
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri))
            throw new QuarkException("链接里找不到有效的分享 URL");
        var mId = Regex.Match(uri.AbsolutePath, @"/s/([A-Za-z0-9]+)");
        if (!mId.Success)
            throw new QuarkException("链接里找不到 /s/<分享ID>");
        string pwdId = mId.Groups[1].Value;
        string pwd = (passcode ?? "").Trim();
        if (string.IsNullOrEmpty(pwd) && !string.IsNullOrEmpty(uri.Query))
        {
            var mQ = Regex.Match(uri.Query, @"(?:^|[?&])pwd=([^&]+)");
            if (mQ.Success) pwd = Uri.UnescapeDataString(mQ.Groups[1].Value);
        }
        if (string.IsNullOrEmpty(pwd))
        {
            var mP = Regex.Match(text, @"(?:提取码|密码|pwd)\s*[:：=]?\s*([A-Za-z0-9]{4,8})", RegexOptions.IgnoreCase);
            if (mP.Success) pwd = mP.Groups[1].Value;
        }
        return (pwdId, pwd);
    }

    public static Dictionary<string, string> CookieToDict(string? cookie)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(cookie)) return d;
        foreach (var raw in cookie.Split(';'))
        {
            var part = raw.Trim();
            int idx = part.IndexOf('=');
            if (idx <= 0) continue;
            d[part[..idx].Trim()] = part[(idx + 1)..].Trim();
        }
        return d;
    }

    public static string CookieHeader(Dictionary<string, string> d) =>
        string.Join("; ", d.Select(kv => $"{kv.Key}={kv.Value}"));

    public static string CookieUid(string? cookie)
    {
        var d = CookieToDict(cookie);
        return d.TryGetValue("__uid", out var v) ? v : "";
    }

    private static void MergeResponseCookies(Dictionary<string, string> d, HttpResponseMessage resp)
    {
        if (!resp.Headers.TryGetValues("Set-Cookie", out var values)) return;
        foreach (var header in values)
        {
            var first = header.Split(';')[0].Trim();
            int idx = first.IndexOf('=');
            if (idx > 0)
                d[first[..idx].Trim()] = first[(idx + 1)..].Trim();
        }
    }

    private static async Task<(JsonObject json, int status)> RequestAsync(
        Dictionary<string, string> cookieDict,
        HttpMethod method,
        string url,
        JsonObject? jsonBody = null,
        string ua = ApiUa,
        CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("Cookie", CookieHeader(cookieDict));
        req.Headers.TryAddWithoutValidation("User-Agent", ua);
        req.Headers.TryAddWithoutValidation("Origin", "https://pan.quark.cn");
        req.Headers.TryAddWithoutValidation("Referer", "https://pan.quark.cn/");
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        if (jsonBody != null)
        {
            string body = jsonBody.ToJsonString();
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        HttpResponseMessage resp;
        try
        {
            resp = await Http.SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new QuarkException($"网络错误：{ex.Message}");
        }

        using (resp)
        {
            MergeResponseCookies(cookieDict, resp);
            string text = await resp.Content.ReadAsStringAsync(ct);
            int code = (int)resp.StatusCode;
            if (code >= 400 && !text.TrimStart().StartsWith("{"))
                throw new QuarkException($"HTTP {code}: {text[..Math.Min(160, text.Length)]}", status: code);
            try
            {
                var node = JsonNode.Parse(text)?.AsObject();
                if (node == null) throw new Exception("empty json");
                return (node, code);
            }
            catch
            {
                throw new QuarkException($"非 JSON 响应 HTTP {code}: {text[..Math.Min(160, text.Length)]}", status: code);
            }
        }
    }

    private static int? GetInt(JsonObject j, string key)
    {
        if (!j.TryGetPropertyValue(key, out var node) || node == null) return null;
        if (int.TryParse(node.ToString(), out int v)) return v;
        return null;
    }

    private static string GetStr(JsonObject j, string key)
    {
        if (!j.TryGetPropertyValue(key, out var node) || node == null) return "";
        return node.ToString();
    }

    private static void Check(JsonObject j, string what)
    {
        int? code = GetInt(j, "code");
        int? status = GetInt(j, "status");
        bool badCode = code.HasValue && code.Value != 0;
        bool badStatus = status.HasValue && status.Value != 200 && status.Value != 0 && code != 0;
        if (badCode || badStatus)
        {
            string msg = GetStr(j, "message");
            if (string.IsNullOrEmpty(msg)) msg = GetStr(j, "msg");
            if (string.IsNullOrEmpty(msg)) msg = $"{what}失败";
            throw new QuarkException($"{what}：{msg} (code={code})", code, status);
        }
    }

    public static async Task<string> RefreshSessionAsync(string cookie, CancellationToken ct = default)
    {
        var d = CookieToDict(cookie);
        try
        {
            await RequestAsync(d, HttpMethod.Get, $"{BaseUrl}/1/clouddrive/config?pr=ucpro&fr=pc", ct: ct);
        }
        catch { }
        return CookieHeader(d);
    }

    public static async Task<(string nickname, string cookie)> AccountInfoAsync(string cookie, CancellationToken ct = default)
    {
        var d = CookieToDict(cookie);
        var (j, _) = await RequestAsync(d, HttpMethod.Get, "https://pan.quark.cn/account/info?fr=pc&platform=pc", ua: WebUa, ct: ct);
        bool ok = j.TryGetPropertyValue("success", out var s) && s != null && s.GetValue<bool>();
        if (!ok)
            throw new QuarkException(GetStr(j, "message") is { Length: > 0 } m ? m : "登录态无效");
        var data = j["data"]?.AsObject();
        string nick = data != null ? GetStr(data, "nickname") : "";
        return (nick, CookieHeader(d));
    }

    public static async Task<(string stoken, string cookie)> ShareTokenAsync(string cookie, string pwdId, string passcode = "", CancellationToken ct = default)
    {
        var d = CookieToDict(cookie);
        var (dt, ms) = Now();
        string url = $"{BaseUrl}/1/clouddrive/share/sharepage/token?pr=ucpro&fr=pc&uc_param_str=&__dt={dt}&__t={ms}";
        var (j, _) = await RequestAsync(d, HttpMethod.Post, url, new JsonObject { ["pwd_id"] = pwdId, ["passcode"] = passcode }, ct: ct);
        Check(j, "获取分享令牌");
        string stoken = j["data"]?["stoken"]?.ToString() ?? "";
        if (string.IsNullOrEmpty(stoken))
            throw new QuarkException("分享令牌为空（链接失效或需要提取码）", GetInt(j, "code"));
        return (stoken, CookieHeader(d));
    }

    public static async Task<(List<ShareFileItem> files, string cookie)> ShareDetailAsync(
        string cookie, string pwdId, string stoken, string pdirFid = "0", CancellationToken ct = default)
    {
        var d = CookieToDict(cookie);
        var all = new List<ShareFileItem>();
        int page = 1;
        while (true)
        {
            var (dt, ms) = Now();
            string url = $"{BaseUrl}/1/clouddrive/share/sharepage/detail" +
                         $"?pr=ucpro&fr=pc&uc_param_str=&pwd_id={Uri.EscapeDataString(pwdId)}" +
                         $"&stoken={Uri.EscapeDataString(stoken)}&pdir_fid={Uri.EscapeDataString(pdirFid)}" +
                         $"&force=0&_page={page}&_size=50&_fetch_banner=0&_fetch_share=0&_fetch_total=1" +
                         $"&_sort=file_type:asc,updated_at:desc&ver=2&fetch_share_full_path=0&__dt={dt}&__t={ms}";
            var (j, _) = await RequestAsync(d, HttpMethod.Get, url, ct: ct);
            Check(j, "获取分享列表");
            var arr = j["data"]?["list"]?.AsArray();
            if (arr == null || arr.Count == 0) break;
            foreach (var item in arr)
            {
                if (item is not JsonObject obj) continue;
                long sz = 0;
                long.TryParse(GetStr(obj, "size"), out sz);
                bool isDir = obj.TryGetPropertyValue("dir", out var dn) && dn != null && dn.GetValue<bool>();
                all.Add(new ShareFileItem
                {
                    Fid = GetStr(obj, "fid"),
                    FileName = GetStr(obj, "file_name"),
                    Size = sz,
                    IsDir = isDir,
                    ShareFidToken = GetStr(obj, "share_fid_token")
                });
            }
            int total = all.Count;
            if (j["metadata"]?["_total"] != null)
                int.TryParse(j["metadata"]!["_total"]!.ToString(), out total);
            if (all.Count >= total) break;
            page++;
        }
        return (all, CookieHeader(d));
    }

    public static async Task<(string token, string cookie)> AcquireDlTokenAsync(string cookie, CancellationToken ct = default)
    {
        var d = CookieToDict(cookie);
        long sec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var (j, _) = await RequestAsync(d, HttpMethod.Post, AccelUrl, new JsonObject
        {
            ["conversation_id"] = "300000" + sec,
            ["conversation_type"] = 3,
            ["msg_id"] = sec + "000"
        }, ua: ClientUa, ct: ct);
        string tok = j["data"]?["token"]?.ToString() ?? "";
        if (string.IsNullOrEmpty(tok))
            throw new QuarkException($"获取加速令牌失败：{GetStr(j, "message")}", GetInt(j, "code"));
        return (tok, CookieHeader(d));
    }

    public static async Task<(DownloadLinkInfo link, string cookie)> ShareDownloadLinkAsync(
        string cookie, string pwdId, string stoken, string fid, string fidToken, CancellationToken ct = default)
    {
        string accel = "";
        try
        {
            (accel, cookie) = await AcquireDlTokenAsync(cookie, ct);
        }
        catch { }

        var d = CookieToDict(cookie);
        string url = $"{BaseUrl}/1/clouddrive/file/download?pr=ucpro&fr=pc&sys=win32&ve=6.9.7.761";
        var (j, _) = await RequestAsync(d, HttpMethod.Post, url, new JsonObject
        {
            ["fids"] = new JsonArray(fid),
            ["fids_token"] = new JsonArray(fidToken),
            ["pwd_id"] = pwdId,
            ["stoken"] = stoken,
            ["speedup_session"] = "",
            ["token"] = accel
        }, ua: ClientUa, ct: ct);

        int? code = GetInt(j, "code");
        int? status = GetInt(j, "status");
        if (status.HasValue && status.Value != 200 && status.Value != 0 && code != 0)
            throw new QuarkException($"获取直链：{GetStr(j, "message")} (code={code})", code, status);
        var arr = j["data"]?.AsArray();
        if (arr == null || arr.Count == 0 || arr[0] is not JsonObject item)
            throw new QuarkException($"未返回直链：{GetStr(j, "message")}", code);
        string dlUrl = GetStr(item, "download_url");
        if (string.IsNullOrEmpty(dlUrl))
            throw new QuarkException("download_url 为空", code);
        long sz = 0;
        long.TryParse(GetStr(item, "size"), out sz);
        string name = GetStr(item, "file_name");
        if (string.IsNullOrEmpty(name)) name = GetStr(item, "filename");
        return (new DownloadLinkInfo
        {
            Url = dlUrl,
            Fid = GetStr(item, "fid") is { Length: > 0 } f ? f : fid,
            Name = name,
            Size = sz
        }, CookieHeader(d));
    }
}
