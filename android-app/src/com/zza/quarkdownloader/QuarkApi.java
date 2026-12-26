package com.zza.quarkdownloader;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

public class QuarkApi {
    public static final String BASE = "https://drive-pc.quark.cn";
    public static final String API_UA =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "quark-cloud-drive/2.5.20 Chrome/100.0.4896.160 Electron/18.3.5.12-a038f7b798 " +
            "Safari/537.36 Channel/pckk_other_ch";
    public static final String WEB_UA =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";
    public static final String CLIENT_UA =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/130.0.0.0 Safari/537.36 QuarkPC/6.9.7.761 QuarkCloudDrivePC/6.9.7.761 " +
            "quark-cloud-drive/2.5.40";
    public static final String ACCEL_URL =
            "https://drive-social-api.quark.cn/1/clouddrive/chat/conv/file/acquire_dl_token" +
            "?pr=ucpro&fr=pc&sys=win32&ve=6.9.7.761&fr=win&la=zh-CN&ch=pckk%40product_guanwan";

    public static class ShareParsed {
        public final String pwdId;
        public final String passcode;
        public ShareParsed(String pwdId, String passcode) {
            this.pwdId = pwdId;
            this.passcode = passcode;
        }
    }

    public static class AccountResult {
        public final String nickname;
        public final String cookie;
        public AccountResult(String nickname, String cookie) {
            this.nickname = nickname;
            this.cookie = cookie;
        }
    }

    public static class TokenResult {
        public final String token;
        public final String cookie;
        public TokenResult(String token, String cookie) {
            this.token = token;
            this.cookie = cookie;
        }
    }

    public static class ShareFile {
        public String fid;
        public String fileName;
        public long size;
        public boolean isDir;
        public String shareFidToken;
    }

    public static class DetailResult {
        public final List<ShareFile> files;
        public final String cookie;
        public DetailResult(List<ShareFile> files, String cookie) {
            this.files = files;
            this.cookie = cookie;
        }
    }

    public static class DownloadLink {
        public String url;
        public String fid;
        public String name;
        public long size;
        public String cookie;
    }

    public static ShareParsed parseShareUrl(String input, String passcodeInput) throws Exception {
        String text = input == null ? "" : input.trim();
        Matcher mu = Pattern.compile("https?://[^\\s<>\"'）】\\]，。]+").matcher(text);
        String target = mu.find() ? mu.group(0) : text;
        Matcher mId = Pattern.compile("/s/([A-Za-z0-9]+)").matcher(target);
        if (!mId.find()) throw new Exception("链接里找不到 /s/<分享ID>");
        String pwdId = mId.group(1);
        String pwd = passcodeInput == null ? "" : passcodeInput.trim();
        if (pwd.isEmpty()) {
            Matcher mq = Pattern.compile("[?&]pwd=([^&#\\s]+)").matcher(target);
            if (mq.find()) pwd = mq.group(1);
        }
        if (pwd.isEmpty()) {
            Matcher mp = Pattern.compile("(?:提取码|密码|pwd)\\s*[:：=]?\\s*([A-Za-z0-9]{4,8})", Pattern.CASE_INSENSITIVE).matcher(text);
            if (mp.find()) pwd = mp.group(1);
        }
        return new ShareParsed(pwdId, pwd);
    }

    public static Map<String, String> cookieToMap(String cookie) {
        Map<String, String> m = new LinkedHashMap<>();
        if (cookie == null || cookie.trim().isEmpty()) return m;
        for (String raw : cookie.split(";")) {
            String part = raw.trim();
            int idx = part.indexOf('=');
            if (idx <= 0) continue;
            m.put(part.substring(0, idx).trim(), part.substring(idx + 1).trim());
        }
        return m;
    }

    public static String mapToCookie(Map<String, String> m) {
        StringBuilder sb = new StringBuilder();
        for (Map.Entry<String, String> e : m.entrySet()) {
            if (sb.length() > 0) sb.append("; ");
            sb.append(e.getKey()).append('=').append(e.getValue());
        }
        return sb.toString();
    }

    public static String cookieUid(String cookie) {
        String v = cookieToMap(cookie).get("__uid");
        return v == null ? "" : v;
    }

    private static void mergeSetCookies(Map<String, String> map, HttpURLConnection conn) {
        Map<String, List<String>> headers = conn.getHeaderFields();
        if (headers == null) return;
        for (Map.Entry<String, List<String>> e : headers.entrySet()) {
            if (e.getKey() == null || !e.getKey().equalsIgnoreCase("Set-Cookie")) continue;
            if (e.getValue() == null) continue;
            for (String h : e.getValue()) {
                if (h == null) continue;
                String first = h.split(";")[0].trim();
                int idx = first.indexOf('=');
                if (idx > 0) {
                    map.put(first.substring(0, idx).trim(), first.substring(idx + 1).trim());
                }
            }
        }
    }

    private static JSONObject requestJson(Map<String, String> cookieMap, String method, String urlStr, String jsonBody, String ua) throws Exception {
        HttpURLConnection conn = (HttpURLConnection) new URL(urlStr).openConnection();
        conn.setRequestMethod(method);
        conn.setConnectTimeout(20000);
        conn.setReadTimeout(30000);
        conn.setInstanceFollowRedirects(true);
        conn.setRequestProperty("Cookie", mapToCookie(cookieMap));
        conn.setRequestProperty("User-Agent", ua);
        conn.setRequestProperty("Origin", "https://pan.quark.cn");
        conn.setRequestProperty("Referer", "https://pan.quark.cn/");
        conn.setRequestProperty("Accept", "application/json, text/plain, */*");
        if (jsonBody != null) {
            conn.setDoOutput(true);
            conn.setRequestProperty("Content-Type", "application/json; charset=UTF-8");
            byte[] bytes = jsonBody.getBytes(StandardCharsets.UTF_8);
            try (OutputStream os = conn.getOutputStream()) {
                os.write(bytes);
            }
        }
        int code = conn.getResponseCode();
        mergeSetCookies(cookieMap, conn);
        InputStream is = code >= 400 ? conn.getErrorStream() : conn.getInputStream();
        StringBuilder sb = new StringBuilder();
        if (is != null) {
            try (BufferedReader br = new BufferedReader(new InputStreamReader(is, StandardCharsets.UTF_8))) {
                String line;
                while ((line = br.readLine()) != null) sb.append(line);
            }
        }
        conn.disconnect();
        String text = sb.toString();
        if (code >= 400 && !text.trim().startsWith("{")) {
            throw new Exception("HTTP " + code + ": " + text.substring(0, Math.min(160, text.length())));
        }
        try {
            return new JSONObject(text);
        } catch (Exception e) {
            throw new Exception("非 JSON 响应 HTTP " + code + ": " + text.substring(0, Math.min(160, text.length())));
        }
    }

    private static void checkResp(JSONObject j, String what) throws Exception {
        int code = j.optInt("code", 0);
        int status = j.optInt("status", 200);
        if (code != 0 || (status != 200 && status != 0)) {
            String msg = j.optString("message", j.optString("msg", what + "失败"));
            throw new Exception(what + "：" + msg + " (code=" + code + ")");
        }
    }

    public static String refreshSession(String cookie) {
        Map<String, String> m = cookieToMap(cookie);
        try {
            requestJson(m, "GET", BASE + "/1/clouddrive/config?pr=ucpro&fr=pc", null, API_UA);
        } catch (Exception ignored) {
        }
        return mapToCookie(m);
    }

    public static AccountResult accountInfo(String cookie) throws Exception {
        Map<String, String> m = cookieToMap(cookie);
        JSONObject j = requestJson(m, "GET", "https://pan.quark.cn/account/info?fr=pc&platform=pc", null, WEB_UA);
        if (!j.optBoolean("success", false)) {
            throw new Exception(j.optString("message", "登录态无效"));
        }
        JSONObject data = j.optJSONObject("data");
        String nick = data != null ? data.optString("nickname", "") : "";
        return new AccountResult(nick, mapToCookie(m));
    }

    public static TokenResult shareToken(String cookie, String pwdId, String passcode) throws Exception {
        Map<String, String> m = cookieToMap(cookie);
        long ms = System.currentTimeMillis();
        long dt = ms % 9900 + 100;
        String url = BASE + "/1/clouddrive/share/sharepage/token?pr=ucpro&fr=pc&uc_param_str=&__dt=" + dt + "&__t=" + ms;
        JSONObject body = new JSONObject();
        body.put("pwd_id", pwdId);
        body.put("passcode", passcode == null ? "" : passcode);
        JSONObject j = requestJson(m, "POST", url, body.toString(), API_UA);
        checkResp(j, "获取分享令牌");
        JSONObject data = j.optJSONObject("data");
        String stoken = data != null ? data.optString("stoken", "") : "";
        if (stoken.isEmpty()) throw new Exception("分享令牌为空（链接失效或需要提取码）");
        return new TokenResult(stoken, mapToCookie(m));
    }

    public static DetailResult shareDetail(String cookie, String pwdId, String stoken, String pdirFid) throws Exception {
        Map<String, String> m = cookieToMap(cookie);
        List<ShareFile> all = new ArrayList<>();
        int page = 1;
        while (true) {
            long ms = System.currentTimeMillis();
            long dt = ms % 9900 + 100;
            String url = BASE + "/1/clouddrive/share/sharepage/detail?pr=ucpro&fr=pc&uc_param_str="
                    + "&pwd_id=" + URLEncoder.encode(pwdId, "UTF-8")
                    + "&stoken=" + URLEncoder.encode(stoken, "UTF-8")
                    + "&pdir_fid=" + URLEncoder.encode(pdirFid, "UTF-8")
                    + "&force=0&_page=" + page + "&_size=50"
                    + "&_fetch_banner=0&_fetch_share=0&_fetch_total=1"
                    + "&_sort=file_type:asc,updated_at:desc&ver=2&fetch_share_full_path=0"
                    + "&__dt=" + dt + "&__t=" + ms;
            JSONObject j = requestJson(m, "GET", url, null, API_UA);
            checkResp(j, "获取分享列表");
            JSONObject data = j.optJSONObject("data");
            JSONArray arr = data != null ? data.optJSONArray("list") : null;
            if (arr == null || arr.length() == 0) break;
            for (int i = 0; i < arr.length(); i++) {
                JSONObject o = arr.optJSONObject(i);
                if (o == null) continue;
                ShareFile f = new ShareFile();
                f.fid = o.optString("fid", "");
                f.fileName = o.optString("file_name", "");
                f.size = o.optLong("size", 0);
                f.isDir = o.optBoolean("dir", false);
                f.shareFidToken = o.optString("share_fid_token", "");
                all.add(f);
            }
            JSONObject meta = j.optJSONObject("metadata");
            int total = meta != null ? meta.optInt("_total", all.size()) : all.size();
            if (all.size() >= total) break;
            page++;
        }
        return new DetailResult(all, mapToCookie(m));
    }

    public static TokenResult acquireDlToken(String cookie) throws Exception {
        Map<String, String> m = cookieToMap(cookie);
        long sec = System.currentTimeMillis() / 1000L;
        JSONObject body = new JSONObject();
        body.put("conversation_id", "300000" + sec);
        body.put("conversation_type", 3);
        body.put("msg_id", sec + "000");
        JSONObject j = requestJson(m, "POST", ACCEL_URL, body.toString(), CLIENT_UA);
        JSONObject data = j.optJSONObject("data");
        String tok = data != null ? data.optString("token", "") : "";
        if (tok.isEmpty()) throw new Exception("获取加速令牌失败：" + j.optString("message", j.toString()));
        return new TokenResult(tok, mapToCookie(m));
    }

    public static DownloadLink shareDownloadLink(String cookie, String pwdId, String stoken, String fid, String fidToken) throws Exception {
        String accel = "";
        try {
            TokenResult tr = acquireDlToken(cookie);
            accel = tr.token;
            cookie = tr.cookie;
        } catch (Exception ignored) {
        }
        Map<String, String> m = cookieToMap(cookie);
        JSONObject body = new JSONObject();
        body.put("fids", new JSONArray().put(fid));
        body.put("fids_token", new JSONArray().put(fidToken == null ? "" : fidToken));
        body.put("pwd_id", pwdId);
        body.put("stoken", stoken);
        body.put("speedup_session", "");
        body.put("token", accel);
        String url = BASE + "/1/clouddrive/file/download?pr=ucpro&fr=pc&sys=win32&ve=6.9.7.761";
        JSONObject j = requestJson(m, "POST", url, body.toString(), CLIENT_UA);
        int code = j.optInt("code", 0);
        int status = j.optInt("status", 200);
        if (status != 200 && status != 0 && code != 0) {
            throw new Exception("获取直链：" + j.optString("message", "") + " (code=" + code + ")");
        }
        JSONArray arr = j.optJSONArray("data");
        if (arr == null || arr.length() == 0) {
            throw new Exception("未返回直链：" + j.optString("message", j.toString()));
        }
        JSONObject item = arr.getJSONObject(0);
        String dlUrl = item.optString("download_url", "");
        if (dlUrl.isEmpty()) throw new Exception("download_url 为空");
        DownloadLink res = new DownloadLink();
        res.url = dlUrl;
        res.fid = item.optString("fid", fid);
        res.name = item.optString("file_name", item.optString("filename", ""));
        res.size = item.optLong("size", 0);
        res.cookie = mapToCookie(m);
        return res;
    }
}
